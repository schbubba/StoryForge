using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Organizations;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// P7.4 hardening and Phase 7 exit proof: additive migration from an older
/// operations.db, saved views, measured/derived metrics, bounded redacted
/// exports, host backup/restore including operations.db, retention purges and
/// two industry flows with a fake adapter and fake secret resolver.
/// </summary>
public sealed class OperationsPhase7ExitProofTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private const string SecretValue = "phase7-secret-value-never-persisted";

    [Fact]
    public async Task Older_operations_database_upgrades_without_losing_data_or_links()
    {
        using var data = new TempDirectory();
        var path = Path.Combine(data.Path, "operations.db");
        var store = new OperationsStore(path);
        ImportSample(store, "org_a");
        var operation = CreateOperation(store, "org_a", "Upgrade engagement");
        var workItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Upgrade work", null, "normal", operation.OperationId,
                null, BaseTime.AddHours(1), null, null),
            Owner,
            BaseTime.AddSeconds(1)).Current;
        var link = store.CreateOperationLink(
            "org_a", operation.OperationId, "project_context", "project",
            "project_1", "user_owner", Owner, BaseTime.AddSeconds(2))!;
        var workItemLink = store.CreateWorkItemLink(
            "org_a", workItem.WorkItemId, "evidence", "artifact",
            "art_upgrade_1", "user_owner", Owner, BaseTime.AddSeconds(3), 1)!;
        var commitment = store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Upgrade promise",
            BaseTime.AddHours(4), null, null, "UTC", null, Owner, BaseTime)!.Current;
        var view = store.CreateSavedView(
            "org_a", "user_owner",
            new SavedViewWriteInput(
                "Open work", "work_items",
                JsonSerializer.SerializeToElement(new { status = "open" }),
                JsonSerializer.SerializeToElement(new { density = "compact" }),
                true),
            BaseTime.AddSeconds(4));

        // Simulate a database written by the previous schema version. Only the
        // additive migration 14 row and its table are absent; all earlier data
        // and links remain.
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var downgrade = connection.CreateCommand();
            downgrade.CommandText = """
                DROP TABLE IF EXISTS operations_saved_views;
                DELETE FROM schema_migrations WHERE version = 14;
                """;
            downgrade.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var upgraded = new OperationsStore(path);
        Assert.Equal(14, upgraded.SchemaVersion);
        Assert.Equal(
            [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14],
            upgraded.AppliedMigrations().Select(item => item.Version));
        Assert.NotNull(upgraded.GetOperation("org_a", operation.OperationId));
        Assert.Equal(workItem.WorkItemId, upgraded.GetWorkItem("org_a", workItem.WorkItemId)!.WorkItemId);
        Assert.Equal(
            link.Link.LinkId,
            Assert.Single(upgraded.ListOperationLinks("org_a", operation.OperationId)).LinkId);
        Assert.Equal(
            workItemLink.Link.LinkId,
            Assert.Single(upgraded.ListWorkItemLinks("org_a", workItem.WorkItemId)).LinkId);
        Assert.Equal(
            commitment.CommitmentId,
            Assert.Single(upgraded.ListCommitments("org_a", operation.OperationId)).CommitmentId);
        Assert.Single(upgraded.ListBusinessEvents("org_a", eventType: "operation.created"));
        Assert.Empty(upgraded.ListSavedViews("org_a", "user_owner"));

        // New saved views work after upgrade, and purge removes them.
        var saved = upgraded.CreateSavedView(
            "org_a", "user_owner",
            new SavedViewWriteInput("Saved after upgrade", "operations", null, null, false),
            BaseTime.AddMinutes(1));
        Assert.Single(upgraded.ListSavedViews("org_a", "user_owner"));
        Assert.True(upgraded.PurgeOrganization("org_a") > 0);
        Assert.Empty(upgraded.ListSavedViews("org_a", "user_owner"));
        Assert.Null(upgraded.GetOperation("org_a", operation.OperationId));
        upgraded.CreateSavedView(
            "org_a", "user_owner",
            new SavedViewWriteInput("Purge all view", "today", null, null, false),
            BaseTime.AddMinutes(2));
        Assert.True(upgraded.PurgeAllData() > 0);
        Assert.Empty(upgraded.ListSavedViews("org_a", "user_owner"));
        await Task.CompletedTask;
    }

    [Fact]
    public void Saved_views_metrics_and_exports_are_bounded_redacted_and_audited()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        ImportSample(store, "org_a");
        ImportSample(store, "org_b");
        var operation = CreateOperation(store, "org_a", "Reports engagement");
        var queue = store.CreateQueue(
            "org_a", "Intake queue", null, null, Owner, BaseTime).Current;
        var dueToday = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Due today", null, "normal", operation.OperationId,
                queue.QueueId, BaseTime.AddHours(2), null, null),
            Owner,
            BaseTime).Current;
        var overdue = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Overdue", null, null, operation.OperationId,
                null, BaseTime.AddDays(-1), null, null),
            Owner,
            BaseTime.AddMinutes(1)).Current;
        store.CreateWorkItemDecision(
            "org_a", dueToday.WorkItemId, "Approve report?", null, null, null,
            null, null, Owner, BaseTime.AddMinutes(4));
        store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "At risk promise",
            BaseTime.AddHours(30), null, null, "UTC", null, Owner, BaseTime);

        // One failed outbox action contributes to the current attention count.
        var connection = store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "MCP hook", "webhook", "vault://integrations/phase7",
                null, JsonSerializer.SerializeToElement(new { endpointUrl = "https://example.test/hook" })),
            BaseTime).Current;
        var ruleGrant = store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_1", [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime).Current;
        var queued = store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:phase7:1",
                JsonSerializer.SerializeToElement(new
                {
                    conditionKey = "overdue",
                    attentionType = "deadline",
                    severity = "high",
                    ruleId = "rule_1",
                })),
            BaseTime).Action;
        var claimed = Assert.Single(store.ClaimDueIntegrationActions(
            "dispatcher", BaseTime.AddSeconds(30), BaseTime.AddSeconds(1)));
        var failed = store.FailIntegrationAction(
            "org_a", claimed.ActionId, "dispatcher", "provider.rejected",
            "Provider rejected the hook.", 1, TimeSpan.Zero, BaseTime.AddSeconds(2));
        Assert.NotNull(failed);
        Assert.Equal(IntegrationActionStatuses.Failed, failed!.Value.Action.Status);
        Assert.Equal(ruleGrant.GrantId, ruleGrant.GrantId);

        var metrics = store.GetPhase7Metrics(
            "org_a", BaseTime.AddMinutes(5),
            BaseTime.Date, BaseTime.Date.AddDays(1));
        Assert.Equal(1, metrics.Counts.DueToday);
        Assert.Equal(1, metrics.Counts.OverdueWorkItems);
        Assert.Equal(2, metrics.Counts.OpenWorkItems);
        Assert.Equal(1, metrics.Counts.WaitingDecisions);
        Assert.Equal(1, metrics.Counts.FailedIntegrationActions);
        Assert.Equal(0, metrics.Counts.FailedRuleRuns);
        Assert.NotEmpty(metrics.Aging);
        Assert.NotEmpty(metrics.ByQueue);
        var related = store.CreateOperationLink(
            "org_a", operation.OperationId, "evidence", "run", "run_evidence_1",
            "user_owner", Owner, BaseTime.AddMinutes(6));
        Assert.NotNull(related);
        Assert.Single(store.ListRelatedOperations("org_a", "run", "run_evidence_1"));
        Assert.Empty(store.ListRelatedOperations("org_b", "run", "run_evidence_1"));

        // Saved views are personal or shared within the organization, and
        // updates increment the version while another organization sees none.
        var own = store.CreateSavedView(
            "org_a", "user_a",
            new SavedViewWriteInput(
                "My overdue", "overdue",
                JsonSerializer.SerializeToElement(new { limit = 25 }), null, false),
            BaseTime.AddMinutes(7));
        var shared = store.CreateSavedView(
            "org_a", "user_b",
            new SavedViewWriteInput("Shared queue", "work_items", null, null, true),
            BaseTime.AddMinutes(8));
        Assert.Equal(2, store.ListSavedViews("org_a", "user_a").Count);
        Assert.Single(store.ListSavedViews("org_a", "user_b"));
        Assert.Empty(store.ListSavedViews("org_b", "user_b"));
        Assert.Null(store.GetSavedView("org_b", own.ViewId));
        Assert.Null(store.UpdateSavedView(
            "org_a", own.ViewId, "user_b",
            new SavedViewWriteInput("Hijack", null, null, null, true),
            BaseTime.AddMinutes(9)));
        var updated = store.UpdateSavedView(
            "org_a", own.ViewId, "user_a",
            new SavedViewWriteInput("My overdue renamed", null, null, null, true),
            BaseTime.AddMinutes(10))!;
        Assert.Equal(2, updated.Version);
        Assert.True(updated.Shared);
        Assert.True(store.DeleteSavedView("org_a", own.ViewId, "user_a"));
        Assert.Null(store.GetSavedView("org_a", own.ViewId));
        Assert.False(store.DeleteSavedView("org_a", own.ViewId, "user_a"));
        Assert.Equal(shared.ViewId, Assert.Single(store.ListSavedViews("org_a", "user_a")).ViewId);

        // Exports use allowlisted columns and are truncated at the requested bound.
        var exported = store.ExportPhase7Rows("org_a", "work_items", null, null, 1);
        Assert.True(exported.Truncated);
        Assert.Single(exported.Rows);
        Assert.Contains("work_item_id", exported.Columns);
        Assert.DoesNotContain("description", exported.Columns);
        Assert.DoesNotContain("assignee_id", exported.Columns);
        Assert.Empty(store.ExportPhase7Rows("org_b", "work_items", null, null, 5).Rows);
        foreach (var dataset in new[]
                 {
                     "operations", "work_items", "commitments",
                     "reservations", "resources", "events",
                 })
        {
            Assert.NotEmpty(store.ExportPhase7Rows("org_a", dataset, null, null, 100).Columns);
        }

        // Event payload export scrubs personal keys and values.
        using (var sqlite = new SqliteConnection(
                   $"Data Source={store.DatabasePath};Pooling=False"))
        {
            sqlite.Open();
            using var insert = sqlite.CreateCommand();
            insert.CommandText = """
                INSERT INTO business_events (
                    event_id, organization_id, event_type, subject_type, subject_id,
                    source, correlation_id, event_key, payload_json, occurred_at, created_at)
                VALUES (
                    'evt_phase7_pii', 'org_a', 'integration.event.received', 'integration_endpoint',
                    'inend_1', 'integration', NULL, 'phase7-pii',
                    '{"email":"person@example.test","contact_phone":"555-0100","customerEmail":"hidden@example.test","safe":"kept"}',
                    $time, $time);
                """;
            insert.Parameters.AddWithValue("$time", BaseTime.ToString("O"));
            insert.ExecuteNonQuery();
        }

        var events = store.ExportPhase7Rows("org_a", "events", null, null, 100);
        var piiRow = Assert.Single(events.Rows, row =>
            row["event_id"]?.ToString() == "evt_phase7_pii");
        var payload = piiRow["payload"]?.ToString() ?? string.Empty;
        Assert.DoesNotContain("person@example.test", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("555-0100", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden@example.test", payload, StringComparison.Ordinal);
        Assert.Contains("kept", payload, StringComparison.Ordinal);

        var auditEvent = new OperationsAuditEvent(
            OperationsAuditEvents.OperationsDataExported,
            "org_a",
            "export",
            "operations_data",
            "work_items",
            new Dictionary<string, object?>
            {
                ["dataset"] = "work_items",
                ["format"] = "csv",
                ["rowCount"] = 1,
                ["truncated"] = true,
                ["limit"] = 1,
            });
        var validated = OperationsAuditContract.Validate(auditEvent);
        Assert.Equal("work_items", validated.GetProperty("dataset").GetString());
        Assert.Equal(1, validated.GetProperty("rowCount").GetInt32());
        Assert.True(validated.GetProperty("truncated").GetBoolean());
        Assert.Equal(1, validated.GetProperty("limit").GetInt32());
        Assert.Equal("csv", auditEvent.Metadata["format"]);
        Assert.DoesNotContain(SecretValue, File.ReadAllText(store.DatabasePath), StringComparison.Ordinal);
        Assert.Equal(overdue.WorkItemId, store.GetWorkItem("org_a", overdue.WorkItemId)!.WorkItemId);
    }

    [Fact]
    public async Task Host_backup_with_operations_database_restores_data_without_cross_org_leaks()
    {
        using var data = new TempDirectory();
        using var restored = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        ImportSample(store, "org_a");
        var operation = CreateOperation(store, "org_a", "Backup engagement");
        var workItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Backed up work", null, "normal", operation.OperationId,
                null, null, null, null),
            Owner, BaseTime).Current;
        var link = store.CreateWorkItemLink(
            "org_a", workItem.WorkItemId, "evidence", "artifact",
            "art_backup_1", "user_owner", Owner, BaseTime.AddSeconds(1), 1)!;
        var view = store.CreateSavedView(
            "org_a", "user_owner",
            new SavedViewWriteInput("Backed up view", "today", null, null, true),
            BaseTime.AddSeconds(2));
        store.CreateConnection(
            "org_b",
            new IntegrationConnectionWriteInput(
                "Other org hook", "webhook", "vault://integrations/other",
                null, null),
            BaseTime.AddSeconds(3));

        var backup = await new HostBackupService(data.Path).CreateAsync();
        var archive = Path.Combine(data.Path, "backups", backup.BackupId + ".zip");
        ZipFile.ExtractToDirectory(archive, restored.Path);
        var restoredPath = Path.Combine(restored.Path, "operations.db");
        Assert.True(File.Exists(restoredPath));
        using (var zip = ZipFile.OpenRead(archive))
        {
            Assert.Contains(zip.Entries, entry => entry.FullName == "operations.db");
        }

        SqliteConnection.ClearAllPools();
        var copy = new OperationsStore(restoredPath);
        Assert.Equal(14, copy.SchemaVersion);
        Assert.NotNull(copy.GetOperation("org_a", operation.OperationId));
        Assert.Equal(workItem.WorkItemId, copy.GetWorkItem("org_a", workItem.WorkItemId)!.WorkItemId);
        Assert.Equal(
            link.Link.LinkId,
            Assert.Single(copy.ListWorkItemLinks("org_a", workItem.WorkItemId)).LinkId);
        Assert.Equal(
            view.ViewId,
            Assert.Single(copy.ListSavedViews("org_a", "user_owner")).ViewId);
        Assert.Single(copy.ListConnections("org_b"));
        Assert.Empty(copy.ListConnections("org_a"));
        Assert.Empty(copy.ListOperations("org_b"));
        Assert.NotEmpty(copy.ListTimeline("org_a", operation.OperationId));
        Assert.NotEmpty(copy.ListBusinessEvents("org_a"));
    }

    [Fact]
    public async Task Industry_examples_prove_evidence_reservations_inbound_outbound_exceptions_and_recovery()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var auditStore = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var audit = new AuditTrail(new AuditService(auditStore), data.Path);
        var recorder = new OperationsAuditRecorder(audit);
        ImportSample(store, "org_a");
        ImportSample(store, "org_b");

        // Professional-services intake: operation, commitment, approval,
        // evidence, resource reservation, signed inbound event, outbound
        // notification and a visible failure.
        var intake = CreateOperation(store, "org_a", "Client intake");
        var workItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Prepare engagement pack", null, "high", intake.OperationId,
                null, BaseTime.AddHours(4), null, null),
            Owner, BaseTime.AddSeconds(1)).Current;
        var decision = store.CreateWorkItemDecision(
            "org_a", workItem.WorkItemId, "Approve engagement pack?", null, null, null,
            null, null, Owner, BaseTime.AddSeconds(2))!.Decision;
        var recorded = store.RecordWorkItemDecision(
            "org_a", workItem.WorkItemId, decision.DecisionId, "approved", "Approved by owner",
            null, null, Owner, BaseTime.AddSeconds(3));
        Assert.NotNull(recorded);
        Assert.Equal("approved", recorded!.Decision.Outcome);
        var evidence = store.CreateWorkItemLink(
            "org_a", workItem.WorkItemId, "evidence", "artifact",
            "art_intake_1", "user_owner", Owner, BaseTime.AddSeconds(4), 1)!;
        Assert.Equal("art_intake_1", evidence.Link.TargetId);

        var resource = CreateResource(store, "org_a", "Intake room", BaseTime);
        var reservation = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource.ResourceId,
                    BaseTime.AddMinutes(5),
                    BaseTime.AddMinutes(25),
                    1)],
                OperationId: intake.OperationId,
                WorkItemId: workItem.WorkItemId,
                HoldMinutes: 15),
            Owner, BaseTime.AddSeconds(5));
        Assert.Equal(OperationsReservationStatuses.Held, reservation.Status);
        var confirmed = store.ConfirmReservationSet(
            "org_a", reservation.ReservationSetId, null, Owner, BaseTime.AddSeconds(6));
        Assert.Equal(OperationsReservationStatuses.Confirmed, confirmed!.Current!.Status);

        var connection = store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Intake hook", "webhook", "vault://integrations/intake",
                null, JsonSerializer.SerializeToElement(new { endpointUrl = "https://example.test/hook" })),
            BaseTime.AddSeconds(7)).Current;
        var endpoint = store.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                connection.ConnectionId, "Intake signed events", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, 4096, 30, 120),
            BaseTime.AddSeconds(8)).Current;
        store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "endpoint", endpoint.EndpointId,
                [IntegrationActionOperations.InboundReceive], null),
            BaseTime.AddSeconds(9));
        store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_intake",
                [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime.AddSeconds(10));
        var adapter = new FakeIntegrationAdapter("webhook")
        {
            Dispatch = _ => IntegrationAdapterResult.UnknownOutcome(
                "timeout", "Provider outcome is unknown after timeout."),
        };
        var service = new OperationsIntegrationService(
            store, recorder, [adapter], new FakeSecretResolver(SecretValue),
            () => BaseTime.AddSeconds(30));
        var inbound = await service.ProcessInboundAsync(
            endpoint,
            Headers("evt_intake_1", "order.created", "valid"),
            "{\"orderId\":\"o_1\"}"u8.ToArray(),
            false);
        Assert.True(inbound.Accepted);
        Assert.Contains(
            store.ListWorkItems("org_a"),
            item => item.Title == "Integration event: order.created");
        Assert.Single(store.ListBusinessEvents("org_a", eventType: "integration.event.received"));

        var notification = store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_intake", "notif:intake:1",
                JsonSerializer.SerializeToElement(new
                {
                    conditionKey = "overdue",
                    attentionType = "deadline",
                    severity = "high",
                    ruleId = "rule_intake",
                })),
            BaseTime.AddSeconds(11)).Action;
        Assert.Equal(1, await service.DispatchOnceAsync());
        var failedAction = store.GetAction("org_a", notification.ActionId)!;
        Assert.Equal(IntegrationActionStatuses.Unknown, failedAction.Status);
        var exception = Assert.Single(store.ListExceptions("org_a"));
        Assert.Equal("open", exception.Status);
        var exceptionWorkItem = store.GetWorkItem("org_a", exception.WorkItemId)!;
        Assert.Equal("integration_exception", exceptionWorkItem.Kind);
        Assert.Empty(store.ListConnections("org_b"));
        Assert.Empty(store.ListWorkItems("org_b"));
        Assert.DoesNotContain(SecretValue, ReadDatabaseText(store.DatabasePath), StringComparison.Ordinal);
        Assert.DoesNotContain(
            SecretValue,
            JsonSerializer.Serialize(auditStore.Query(new AuditQuery(Category: "operations", Limit: 300))),
            StringComparison.Ordinal);

        // Incident response example: operation, reservation, failed/exception
        // work item and evidence link in the same organization.
        var incident = CreateOperation(store, "org_a", "Incident response");
        var incidentWork = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Contain incident", null, "urgent", incident.OperationId,
                null, BaseTime.AddHours(1), null, null),
            Owner, BaseTime.AddMinutes(1)).Current;
        var incidentResource = CreateResource(store, "org_a", "Responder", BaseTime.AddMinutes(5));
        var incidentReservation = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    incidentResource.ResourceId,
                    BaseTime.AddMinutes(10),
                    BaseTime.AddMinutes(20),
                    1)],
                OperationId: incident.OperationId,
                WorkItemId: incidentWork.WorkItemId,
                HoldMinutes: 10),
            Owner, BaseTime.AddMinutes(2));
        Assert.Equal(OperationsReservationStatuses.Held, incidentReservation.Status);
        var incidentException = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "integration_exception", "Failed incident notification", null, "high",
                incident.OperationId, null, null, null, null),
            Owner, BaseTime.AddMinutes(3)).Current;
        var incidentEvidence = store.CreateWorkItemLink(
            "org_a", incidentException.WorkItemId, "evidence", "run",
            "run_incident_1", "user_owner", Owner, BaseTime.AddMinutes(4))!;
        Assert.Equal("run_incident_1", incidentEvidence.Link.TargetId);

        // Restart recovery: reopen the store and confirm durable data and links.
        SqliteConnection.ClearAllPools();
        var reopened = new OperationsStore(store.DatabasePath);
        Assert.NotNull(reopened.GetOperation("org_a", intake.OperationId));
        Assert.NotNull(reopened.GetOperation("org_a", incident.OperationId));
        Assert.Single(reopened.ListExceptions("org_a"));
        Assert.Single(reopened.ListWorkItemLinks("org_a", incidentException.WorkItemId));
        Assert.Equal(2, reopened.ListReservationSets("org_a").Count);
        Assert.Empty(reopened.ListOperations("org_b"));
        Assert.DoesNotContain(SecretValue, ReadDatabaseText(store.DatabasePath), StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    private static void ImportSample(OperationsStore store, string organizationId)
    {
        var catalog = new OperationsSampleCatalog(RepositoryPath("samples"));
        var sample = catalog.Find("professional-services", "v1")
            ?? throw new InvalidOperationException("Professional services sample was not found.");
        foreach (var draft in sample.OperationTypes)
        {
            store.CreateOperationTypeDraft(organizationId, draft, BaseTime);
            store.PublishOperationType(organizationId, draft.TypeKey, 1, BaseTime);
        }

        foreach (var draft in sample.RecordTypes)
        {
            store.CreateRecordTypeDraft(organizationId, draft, BaseTime);
            store.PublishRecordType(organizationId, draft.TypeKey, 1, BaseTime);
        }
    }

    private static OperationRecord CreateOperation(
        OperationsStore store,
        string organizationId,
        string title) =>
        store.CreateOperation(
            organizationId, "engagement", null, title, null, null, null, null,
            Json("""{"engagement_summary":"Phase 7 intake","service_line":"advisory"}"""),
            Owner, BaseTime);

    private static ResourceRecord CreateResource(
        OperationsStore store,
        string organizationId,
        string name,
        DateTimeOffset start) 
    {
        var calendar = store.CreateCalendar(
            organizationId,
            new OperationsCalendarWriteInput(
                "Wednesday hours", null, false, "UTC",
                [new OperationsCalendarWeeklyWindow("wed", "09:00", "17:00")],
                [], [], []),
            Owner,
            BaseTime).Current!;
        var type = store.CreateResourceType(
            organizationId,
            new ResourceTypeWriteInput(
                $"type_{name.Replace(' ', '_').ToLowerInvariant()}",
                "Room", null, OperationsResourceCapacityShapes.Quantity,
                2, 1, false, 0, 0, 0),
            Owner,
            start).Current!;
        return store.CreateResource(
            organizationId,
            new ResourceWriteInput(
                type.ResourceTypeId, name, null, false,
                OperationsResourceStatuses.Active, "UTC",
                calendar.CalendarId, true, null, null, false, 1, null, false,
                [], [], 0, 0, 0),
            Owner,
            start).Current!;
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static Dictionary<string, string> Headers(
        string eventId,
        string eventType,
        string signature) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["X-StoryForge-Event-Id"] = eventId,
            ["X-StoryForge-Event-Type"] = eventType,
            ["X-StoryForge-Signature"] = signature,
        };

    private static string ReadDatabaseText(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Repository root not found."),
            relative);
    }

    private sealed class FakeSecretResolver(string? secret) : IIntegrationSecretResolver
    {
        public Task<string?> ResolveSecretAsync(
            string organizationId,
            string connectionId,
            string secretReference,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                secretReference.StartsWith("vault://", StringComparison.Ordinal)
                    ? secret
                    : null);
    }

    private sealed class FakeIntegrationAdapter(string kind) : IIntegrationAdapter
    {
        public string Kind { get; } = kind;

        public Func<IntegrationAdapterRequest, IntegrationAdapterResult> Dispatch { get; set; } =
            _ => IntegrationAdapterResult.Success();

        public Task<IntegrationVerificationResult> VerifyInboundAsync(
            IntegrationVerificationRequest request,
            CancellationToken cancellationToken)
        {
            if (!request.Headers.TryGetValue("X-StoryForge-Signature", out var signature)
                || !string.Equals(signature, "valid", StringComparison.Ordinal))
            {
                return Task.FromResult(new IntegrationVerificationResult(
                    false, "verification.invalid",
                    request.Headers.GetValueOrDefault("X-StoryForge-Event-Id"), null));
            }

            return Task.FromResult(new IntegrationVerificationResult(
                true, null,
                request.Headers.GetValueOrDefault("X-StoryForge-Event-Id"),
                request.Headers.GetValueOrDefault("X-StoryForge-Event-Type")));
        }

        public Task<IntegrationAdapterResult> DispatchAsync(
            IntegrationAdapterRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(Dispatch(request));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-operations-phase7-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
