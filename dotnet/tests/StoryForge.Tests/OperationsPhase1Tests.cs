using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.Calendar;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Organizations;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// P1.4 operational visibility, timeline paging and links, and Phase 1
/// hardening: backup, owner reset, organization removal, retention, privacy,
/// and migration upgrade behavior.
/// </summary>
public sealed class OperationsPhase1Tests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Organization_timeline_pages_with_a_cursor_and_links_entities()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        ImportSample(store, "org_a");
        var operation = store.CreateOperation(
            "org_a",
            "engagement",
            null,
            "Acme engagement",
            null,
            null,
            null,
            null,
            Json("""{"engagement_summary":"Intake","service_line":"advisory"}"""),
            Owner,
            BaseTime);
        var link = store.CreateOperationLink(
            "org_a",
            operation.OperationId,
            "project_context",
            "project",
            "project_1",
            "user_owner",
            Owner,
            BaseTime.AddSeconds(1))!;
        var workItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "Send intake pack",
                null,
                "normal",
                operation.OperationId,
                null,
                null,
                null,
                null),
            Owner,
            BaseTime.AddSeconds(2)).Current;
        store.AssignWorkItem(
            "org_a",
            workItem.WorkItemId,
            "person",
            "user_owner",
            null,
            null,
            Owner,
            BaseTime.AddSeconds(3));
        store.CreateWorkItemDecision(
            "org_a",
            workItem.WorkItemId,
            "Approve the engagement?",
            null,
            DecisionOutcomes.Approved,
            null,
            null,
            null,
            Owner,
            BaseTime.AddSeconds(4));

        var first = store.ListOrganizationTimelinePage("org_a", limit: 3);
        Assert.Equal(3, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.True(first.Items[0].Sequence > first.Items[1].Sequence);
        var seen = first.Items.Select(item => item.Sequence).ToList();
        string? cursor = first.NextCursor;
        while (cursor is not null)
        {
            var page = store.ListOrganizationTimelinePage(
                "org_a",
                limit: 3,
                beforeSequence: long.Parse(cursor));
            seen.AddRange(page.Items.Select(item => item.Sequence));
            cursor = page.NextCursor;
        }

        var all = store.ListOrganizationTimelinePage("org_a", limit: 200).Items;
        Assert.Equal(all.Select(item => item.Sequence), seen);
        Assert.True(seen.SequenceEqual(seen.OrderByDescending(sequence => sequence)));

        // The operation timeline pages oldest first with its own cursor.
        var operationFirst = store.ListTimelinePage("org_a", operation.OperationId, limit: 2);
        Assert.Equal(2, operationFirst.Items.Count);
        Assert.NotNull(operationFirst.NextCursor);
        var operationSecond = store.ListTimelinePage(
            "org_a",
            operation.OperationId,
            limit: 2,
            afterSequence: long.Parse(operationFirst.NextCursor!));
        Assert.NotEmpty(operationSecond.Items);
        Assert.All(
            operationSecond.Items,
            item => Assert.True(item.Sequence > operationFirst.Items[^1].Sequence));

        // Entries carry the metadata needed for typed links.
        var decisionEntry = all.Single(entry => entry.EventType == "decision.recorded");
        Assert.Contains(workItem.WorkItemId, decisionEntry.MetadataJson, StringComparison.Ordinal);
        var linkEntry = all.Single(entry => entry.EventType == "operation.link.created");
        Assert.Contains("\"targetType\":\"project\"", linkEntry.MetadataJson, StringComparison.Ordinal);
        Assert.Contains(link.Link.LinkId, store.ListOperationLinks("org_a", operation.OperationId)
            .Select(item => item.LinkId));
    }

    [Fact]
    public void Today_and_overdue_lists_compare_due_times_without_terminal_items()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        ImportSample(store, "org_a");
        var operation = store.CreateOperation(
            "org_a",
            "engagement",
            null,
            "Acme engagement",
            null,
            null,
            null,
            null,
            Json("""{"engagement_summary":"Intake","service_line":"advisory"}"""),
            Owner,
            BaseTime);
        var dueToday = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Due today", null, null, operation.OperationId, null,
                BaseTime.AddHours(6), null, null),
            Owner,
            BaseTime).Current;
        var overdue = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Overdue", null, null, operation.OperationId, null,
                BaseTime.AddHours(-2), null, null),
            Owner,
            BaseTime).Current;
        var cancelledInWindow = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Cancelled in window", null, null,
                operation.OperationId, null, BaseTime.AddHours(1), null, null),
            Owner,
            BaseTime).Current;
        store.CancelWorkItem(
            "org_a", cancelledInWindow.WorkItemId, "duplicate_scope", null, null, Owner,
            BaseTime.AddMinutes(1));
        // A terminal item with a past due time never appears overdue.
        var cancelled = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Cancelled overdue", null, null, operation.OperationId,
                null, BaseTime.AddHours(-4), null, null),
            Owner,
            BaseTime).Current;
        store.CancelWorkItem(
            "org_a", cancelled.WorkItemId, "duplicate_scope", null, null, Owner,
            BaseTime.AddMinutes(1));

        var dueInWindow = store.ListWorkItemsDueBetween(
            "org_a", BaseTime.AddHours(-4), BaseTime.AddHours(12));
        Assert.Contains(dueInWindow, item => item.WorkItemId == dueToday.WorkItemId);
        Assert.DoesNotContain(
            dueInWindow, item => item.WorkItemId == cancelledInWindow.WorkItemId);
        Assert.DoesNotContain(dueInWindow, item => WorkItemStates.IsTerminal(item.Status));

        var overdueItems = store.ListOverdueWorkItems("org_a", BaseTime);
        Assert.Contains(overdueItems, item => item.WorkItemId == overdue.WorkItemId);
        Assert.DoesNotContain(
            overdueItems, item => item.WorkItemId == cancelledInWindow.WorkItemId);
        Assert.DoesNotContain(overdueItems, item => item.WorkItemId == cancelled.WorkItemId);

        var commitmentToday = store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Today promise",
            BaseTime.AddHours(3), null, null, "UTC", null, Owner, BaseTime)!.Current;
        var commitmentOverdue = store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Overdue promise",
            BaseTime.AddHours(-1), null, null, "UTC", null, Owner, BaseTime)!.Current;
        Assert.Contains(
            store.ListCommitmentsDueBetween("org_a", BaseTime.AddHours(-2), BaseTime.AddHours(12)),
            item => item.CommitmentId == commitmentToday.CommitmentId);
        Assert.Contains(
            store.ListOverdueCommitments("org_a", BaseTime),
            item => item.CommitmentId == commitmentOverdue.CommitmentId);

        var decisionId = store.CreateWorkItemDecision(
            "org_a",
            workItemId: dueToday.WorkItemId,
            prompt: "Approve intake?",
            dueAt: BaseTime.AddHours(-1),
            outcome: null,
            note: null,
            expectedUpdatedAt: null,
            expectedVersion: null,
            Owner,
            BaseTime.AddMinutes(2))!.Decision.DecisionId;
        var inbox = store.ListOrganizationDecisions("org_a", DecisionStatuses.Open);
        var item = Assert.Single(inbox, row => row.Decision.DecisionId == decisionId);
        Assert.Equal("Due today", item.WorkItemTitle);
        Assert.Equal(WorkItemStates.WaitingForDecision, item.WorkItemStatus);
        Assert.Empty(store.ListOrganizationDecisions("org_b", DecisionStatuses.Open));
    }

    [Fact]
    public void Upgrade_from_schema_version_three_preserves_operations_data()
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Path, "operations.db");
        var store = new OperationsStore(path);
        Assert.Equal(14, store.SchemaVersion);
        ImportSample(store, "org_a");
        var operation = store.CreateOperation(
            "org_a", "engagement", null, "Upgrade engagement", null, null, null, null,
            Json("""{"engagement_summary":"Keep me","service_line":"advisory"}"""),
            Owner, BaseTime);
        store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Upgrade item", null, null, operation.OperationId,
                null, BaseTime.AddHours(1), null, null),
            Owner, BaseTime);
        var link = store.CreateOperationLink(
            "org_a", operation.OperationId, "project_context", "project", "project_1",
            "user_owner", Owner, BaseTime.AddSeconds(1))!;

        // Simulate a database written by the previous schema version.
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var downgrade = connection.CreateCommand();
            downgrade.CommandText = """
                DROP INDEX operation_timeline_org_sequence;
                DROP INDEX operation_timeline_org_operation_sequence;
                DROP INDEX work_items_org_due;
                DROP INDEX work_item_decisions_org_status_due;
                DROP INDEX commitments_org_due;
                DROP INDEX operation_links_org_source;
                DROP INDEX operation_links_unique_target;
                CREATE TABLE operation_links_old (
                    organization_id TEXT NOT NULL,
                    link_id TEXT NOT NULL,
                    operation_id TEXT NOT NULL,
                    source_type TEXT NOT NULL,
                    source_id TEXT NOT NULL,
                    target_type TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    relation TEXT NOT NULL,
                    created_by_user_id TEXT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (organization_id, link_id),
                    UNIQUE (organization_id, operation_id, target_type, target_id, relation)
                );
                INSERT INTO operation_links_old (
                    organization_id, link_id, operation_id, source_type, source_id,
                    target_type, target_id, relation, created_by_user_id, created_at)
                SELECT organization_id, link_id, operation_id, source_type, source_id,
                       target_type, target_id, relation, created_by_user_id, created_at
                FROM operation_links;
                DROP TABLE operation_links;
                ALTER TABLE operation_links_old RENAME TO operation_links;
                CREATE INDEX operation_links_org_operation
                    ON operation_links (organization_id, operation_id, created_at, link_id);
                DROP TABLE IF EXISTS trigger_fires;
                DROP TABLE IF EXISTS triggers;
                DROP INDEX IF EXISTS commitments_org_calendar;
                ALTER TABLE commitments DROP COLUMN calendar_id;
                ALTER TABLE commitments DROP COLUMN deadline_kind;
                ALTER TABLE commitments DROP COLUMN deadline_amount;
                ALTER TABLE commitments DROP COLUMN deadline_anchor_at;
                DROP TABLE IF EXISTS commitment_breaches;
                DROP TABLE IF EXISTS commitment_risk_policies;
                DROP TABLE IF EXISTS reservations;
                DROP TABLE IF EXISTS reservation_sets;
                DROP TABLE IF EXISTS resources;
                DROP TABLE IF EXISTS resource_types;
                DROP TABLE IF EXISTS calendars;
                DROP TABLE IF EXISTS organization_time_zones;
                DROP TABLE IF EXISTS operations_saved_views;
                DROP TABLE IF EXISTS integration_action_exceptions;
                DROP TABLE IF EXISTS integration_action_outbox;
                DROP TABLE IF EXISTS integration_inbound_receipts;
                DROP TABLE IF EXISTS integration_inbound_endpoints;
                DROP TABLE IF EXISTS integration_connection_grants;
                DROP TABLE IF EXISTS integration_connections;
                DELETE FROM schema_migrations WHERE version >= 4 AND version <= 14;
                """;
            downgrade.ExecuteNonQuery();
        }

        var upgraded = new OperationsStore(path);
        Assert.Equal(14, upgraded.SchemaVersion);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14], upgraded.AppliedMigrations().Select(item => item.Version));
        Assert.NotNull(upgraded.GetOperation("org_a", operation.OperationId));
        Assert.Single(upgraded.ListWorkItems("org_a"));
        Assert.Single(upgraded.ListOperationTypes("org_a", "published"));
        Assert.Single(upgraded.ListTimeline("org_a", operation.OperationId),
            entry => entry.EventType == "operation.created");
        var preserved = Assert.Single(upgraded.ListOperationLinks("org_a", operation.OperationId));
        Assert.Equal(link.Link.LinkId, preserved.LinkId);
        Assert.Null(preserved.TargetVersion);

        using var verify = new SqliteConnection($"Data Source={path}");
        verify.Open();
        using var indexes = verify.CreateCommand();
        indexes.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'index' AND name IN (
                'operation_timeline_org_sequence',
                'operation_timeline_org_operation_sequence',
                'work_items_org_due',
                'work_item_decisions_org_status_due',
                'commitments_org_due',
                'operation_links_org_source',
                'operation_links_unique_target');
            """;
        Assert.Equal(7L, Convert.ToInt64(indexes.ExecuteScalar()));
    }

    [Fact]
    public void Purge_removes_only_one_organization_and_prunes_old_idempotency_keys()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        foreach (var organization in new[] { "org_a", "org_b" })
        {
            ImportSample(store, organization);
            var operation = store.CreateOperation(
                organization, "engagement", null, "Engagement", null, null, null, null,
                Json("""{"engagement_summary":"Intake","service_line":"advisory"}"""),
                Owner, BaseTime);
            store.CreateRecord(
                organization, operation.OperationId, "client", null, null,
                Json("""{"legal_name":"Client secret name"}"""), null, null, Owner, BaseTime);
            store.CreateWorkItem(
                organization,
                new WorkItemCreateInput("task", "Item", null, null, operation.OperationId,
                    null, null, null, null),
                Owner, BaseTime);
            store.SaveIdempotency(new OperationsIdempotencyRecord(
                organization, "old-key", "fingerprint", 201, "application/json",
                null, "{}", null, BaseTime.AddHours(-48)));
            store.SaveIdempotency(new OperationsIdempotencyRecord(
                organization, "new-key", "fingerprint", 201, "application/json",
                null, "{}", null, BaseTime));
        }

        var removed = store.PurgeOrganization("org_a");
        Assert.True(removed > 0);
        Assert.Empty(store.ListOperations("org_a"));
        Assert.Empty(store.ListWorkItems("org_a"));
        Assert.Empty(store.ListRecordTypes("org_a"));
        Assert.Empty(store.ListOrganizationTimelinePage("org_a").Items);
        Assert.Empty(store.ListParties("org_a"));
        Assert.DoesNotContain("org_a", ReadColumns(
            Path.Combine(root.Path, "operations.db"), "organization_id", "operation_timeline"));
        Assert.NotEmpty(store.ListOperations("org_b"));
        Assert.NotEmpty(store.ListWorkItems("org_b"));
        Assert.NotEmpty(store.ListOrganizationTimelinePage("org_b").Items);

        Assert.False(store.TryGetIdempotency("org_a", "old-key", out _));
        Assert.Equal(1, store.PurgeAllIdempotencyBefore(BaseTime.AddHours(-1)));
        Assert.False(store.TryGetIdempotency("org_b", "old-key", out _));
        Assert.True(store.TryGetIdempotency("org_b", "new-key", out _));

        Assert.True(store.PurgeAllData() > 0);
        Assert.Empty(store.ListOperations("org_b"));
        Assert.Empty(store.ListOrganizationTimelinePage("org_b").Items);
    }

    [Fact]
    public async Task Host_backup_includes_operations_database_and_data()
    {
        using var data = new TempDirectory();
        using var restored = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        ImportSample(store, "org_a");
        var operation = store.CreateOperation(
            "org_a", "engagement", null, "Backed up engagement", null, null, null, null,
            Json("""{"engagement_summary":"Backup intake","service_line":"advisory"}"""),
            Owner, BaseTime);
        store.CreateRecord(
            "org_a", operation.OperationId, "client", null, null,
            Json("""{"legal_name":"Backed up client"}"""), null, null, Owner, BaseTime);

        var backup = await new HostBackupService(data.Path).CreateAsync();
        var archive = Path.Combine(data.Path, "backups", backup.BackupId + ".zip");
        ZipFile.ExtractToDirectory(archive, restored.Path);
        var restoredPath = Path.Combine(restored.Path, "operations.db");
        Assert.True(File.Exists(restoredPath));
        var copy = new OperationsStore(restoredPath);
        Assert.NotNull(copy.GetOperation("org_a", operation.OperationId));
        Assert.Single(copy.ListRecords("org_a", operation.OperationId));
        Assert.NotEmpty(copy.ListTimeline("org_a", operation.OperationId));
    }

    [Fact]
    public async Task Owner_reset_clears_operations_data_and_keeps_project_and_run_data()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var operationsPath = Path.Combine(data.Path, "operations.db");
        var calendarPath = Path.Combine(data.Path, "calendar.db");
        await using (var local = await StartLocalAsync(data.Path))
        {
            // The host created runs.db, app.db, operations.db and calendar.db.
            Assert.True(File.Exists(operationsPath));
            Assert.True(File.Exists(calendarPath));
        }

        var calendarBefore = new CalendarStore(calendarPath);
        var calendarRecord = calendarBefore.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: OrganizationIds.LocalOrganization,
                calendarId: "cal_reset"));
        _ = calendarBefore.CreateEvent(
            CalendarTestSupport.EventRecord(calendarRecord, eventId: "cevt_reset"),
            BaseTime);
        Assert.NotEmpty(calendarBefore.ListCalendars(OrganizationIds.LocalOrganization));

        var store = new OperationsStore(operationsPath);
        ImportSample(store, OrganizationIds.LocalOrganization);
        var operation = store.CreateOperation(
            OrganizationIds.LocalOrganization, "engagement", null, "Reset engagement",
            null, null, null, null,
            Json("""{"engagement_summary":"Reset intake","service_line":"advisory"}"""),
            Owner, BaseTime);
        store.CreateWorkItem(
            OrganizationIds.LocalOrganization,
            new WorkItemCreateInput("task", "Reset item", null, null, operation.OperationId,
                null, null, null, null),
            Owner, BaseTime);
        Assert.NotEmpty(store.ListOperations(OrganizationIds.LocalOrganization));

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data.Path,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);

        Assert.Equal(0, code);
        Assert.Contains("operations data", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(data.Path, "runs.db")));
        Assert.True(File.Exists(calendarPath));
        var after = new OperationsStore(operationsPath);
        Assert.Empty(after.ListOperations(OrganizationIds.LocalOrganization));
        Assert.Empty(after.ListOrganizationTimelinePage(OrganizationIds.LocalOrganization).Items);
        Assert.Empty(after.ListOperationTypes(OrganizationIds.LocalOrganization));
        var calendarAfter = new CalendarStore(calendarPath);
        Assert.Empty(calendarAfter.ListCalendars(OrganizationIds.LocalOrganization));
        Assert.Null(calendarAfter.GetEvent(
            OrganizationIds.LocalOrganization,
            "cevt_reset",
            includeCancelled: true));
    }

    [Fact]
    public void Personal_and_secret_like_definition_fields_stay_out_of_records_and_metadata()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var draft = new RecordTypeDefinitionDraft(
            "contact",
            "Contact",
            null,
            new RecordTypeDefinitionSchema(
                "open",
                ["open"],
                new Dictionary<string, IReadOnlyList<string>> { ["open"] = [] },
                [
                    new OperationsFieldDefinition("full_name", "text", Required: true, Searchable: true),
                    new OperationsFieldDefinition(
                        "contact_email", "text", Searchable: false, Sensitivity: "personal"),
                ],
                []));
        store.CreateRecordTypeDraft("org_a", draft, BaseTime);
        store.PublishRecordType("org_a", "contact", 1, BaseTime);

        var operationSchema = new OperationTypeDefinitionSchema(
            "open",
            ["open", "closed", "cancelled"],
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["open"] = ["closed", "cancelled"],
                ["closed"] = [],
                ["cancelled"] = [],
            },
            [new OperationsFieldDefinition("summary", "text", Required: true)],
            [],
            null,
            null,
            null);
        var operationDraft = new OperationTypeDefinitionDraft("case", "Case", null, operationSchema);
        store.CreateOperationTypeDraft("org_a", operationDraft, BaseTime);
        store.PublishOperationType("org_a", "case", 1, BaseTime);

        var operation = store.CreateOperation(
            "org_a", "case", null, "Private case", null, null, null, null,
            Json("""{"summary":"safe"}"""), Owner, BaseTime);
        var record = store.CreateRecord(
            "org_a",
            operation.OperationId,
            "contact",
            null,
            null,
            Json("""{"full_name":"Searchable Name","contact_email":"private@example.test"}"""),
            null,
            null,
            Owner,
            BaseTime.AddSeconds(1));

        var databasePath = Path.Combine(root.Path, "operations.db");
        var indexed = ReadColumn(databasePath, "value_text", "record_index");
        Assert.Contains("Searchable Name", indexed);
        Assert.All(indexed, value =>
            Assert.DoesNotContain("private@example.test", value, StringComparison.Ordinal));
        var timeline = string.Join('\n', ReadColumn(databasePath, "metadata_json", "operation_timeline"));
        Assert.DoesNotContain("private@example.test", timeline, StringComparison.Ordinal);
        Assert.DoesNotContain("Searchable Name", timeline, StringComparison.Ordinal);
        Assert.NotNull(record);

        // Secret-like field names are refused when a definition is validated.
        var secretDraft = new RecordTypeDefinitionDraft(
            "bad_contact",
            "Bad contact",
            null,
            new RecordTypeDefinitionSchema(
                "open",
                ["open"],
                new Dictionary<string, IReadOnlyList<string>> { ["open"] = [] },
                [new OperationsFieldDefinition("api_secret", "text", Required: false)],
                []));
        Assert.Throws<OperationsValidationException>(
            () => store.CreateRecordTypeDraft("org_a", secretDraft, BaseTime));
        Assert.Throws<OperationsValidationException>(
            () => OperationsDefinitionValidator.NormalizeOperationType(
                new OperationTypeDefinitionDraft(
                    "bad_case",
                    "Bad case",
                    null,
                    operationSchema with
                    {
                        Fields = [new OperationsFieldDefinition("access_token", "text", Required: false)],
                    })));
    }

    [Fact]
    public async Task Today_overdue_and_decision_inbox_routes_use_as_of_timezone_and_permissions()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        // Set the display time zone preference used for the local day window.
        using (var preference = await SendNetworkAsync(
                   owner,
                   HttpMethod.Patch,
                   "/api/user/preferences",
                   new { timezone = "America/New_York" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, preference.StatusCode);
        }

        using (var import = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "views-import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationId;
        using (var create = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Views engagement",
                       fields = new { engagement_summary = "Intake", service_line = "advisory" },
                   },
                   csrf,
                   "views-op"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        // 2026-12-22T15:00Z is 10:00 in New York: the local day runs
        // 05:00Z to 05:00Z the next day.
        async Task<string> CreateWorkItemAsync(string title, string? dueAt, string key)
        {
            using var response = await SendNetworkAsync(
                owner,
                HttpMethod.Post,
                "/api/operations/work-items",
                new
                {
                    title,
                    kind = "task",
                    operationId,
                    dueAt,
                },
                csrf,
                key);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("workItemId").GetString()!;
        }

        var dueTodayId = await CreateWorkItemAsync("Today item", "2026-12-22T20:00:00Z", "wi-today");
        var overdueId = await CreateWorkItemAsync("Overdue item", "2026-12-22T04:00:00Z", "wi-overdue");
        await CreateWorkItemAsync("Tomorrow item", "2026-12-23T06:00:00Z", "wi-tomorrow");

        string decisionId;
        using (var decision = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{dueTodayId}/decision",
                   new { prompt = "Approve intake?" },
                   csrf,
                   "decision-open"))
        {
            Assert.Equal(HttpStatusCode.Created, decision.StatusCode);
            using var body = JsonDocument.Parse(await decision.Content.ReadAsStringAsync());
            decisionId = body.RootElement.GetProperty("decision").GetProperty("decisionId").GetString()!;
        }

        using (var commitment = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/{operationId}/commitments",
                   new
                   {
                       kind = "delivery",
                       title = "Overdue commitment",
                       dueAt = "2026-12-22T04:30:00Z",
                       timeZone = "UTC",
                   },
                   csrf,
                   "commitment-overdue"))
        {
            Assert.Equal(HttpStatusCode.Created, commitment.StatusCode);
        }

        using (var today = await owner.GetAsync("/api/operations/today?asOf=2026-12-22T15:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, today.StatusCode);
            using var body = JsonDocument.Parse(await today.Content.ReadAsStringAsync());
            Assert.Equal("America/New_York", body.RootElement.GetProperty("timeZone").GetString());
            Assert.Equal(
                DateTimeOffset.Parse("2026-12-22T05:00:00Z"),
                body.RootElement.GetProperty("dayStart").GetDateTimeOffset());
            Assert.Equal(
                DateTimeOffset.Parse("2026-12-23T05:00:00Z"),
                body.RootElement.GetProperty("dayEnd").GetDateTimeOffset());
            var dueToday = body.RootElement.GetProperty("dueToday").EnumerateArray()
                .Select(item => item.GetProperty("workItemId").GetString()).ToArray();
            Assert.Contains(dueTodayId, dueToday);
            Assert.DoesNotContain(overdueId, dueToday);
            Assert.Equal(0, body.RootElement.GetProperty("dueCommitments").GetArrayLength());
            var waiting = body.RootElement.GetProperty("waitingDecisions").EnumerateArray().ToArray();
            Assert.Equal(decisionId, waiting[0].GetProperty("decision")
                .GetProperty("decisionId").GetString());
            Assert.Equal("Today item", waiting[0].GetProperty("workItemTitle").GetString());
        }

        using (var overdue = await owner.GetAsync("/api/operations/overdue?asOf=2026-12-22T15:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, overdue.StatusCode);
            using var body = JsonDocument.Parse(await overdue.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("workItems").EnumerateArray()
                .Select(item => item.GetProperty("workItemId").GetString()).ToArray();
            Assert.Contains(overdueId, items);
            Assert.DoesNotContain(dueTodayId, items);
            Assert.Equal(1, body.RootElement.GetProperty("commitments").GetArrayLength());
            // The open decision has no due time, so it is not overdue.
            Assert.Equal(0, body.RootElement.GetProperty("decisions").GetArrayLength());
        }

        using (var inbox = await owner.GetAsync("/api/operations/decisions?status=open"))
        {
            Assert.Equal(HttpStatusCode.OK, inbox.StatusCode);
            using var body = JsonDocument.Parse(await inbox.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("Today item", item.GetProperty("workItemTitle").GetString());
            Assert.Equal(WorkItemStates.WaitingForDecision, item.GetProperty("workItemStatus").GetString());
        }

        using (var invalid = await owner.GetAsync("/api/operations/today?asOf=not-a-date"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        // The timeline view carries cursor pagination and typed links.
        using (var timeline = await owner.GetAsync("/api/operations/timeline?limit=2"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("items").GetArrayLength());
            var cursor = body.RootElement.GetProperty("nextCursor").GetString();
            Assert.False(string.IsNullOrWhiteSpace(cursor));
            using var next = await owner.GetAsync(
                $"/api/operations/timeline?limit=2&cursor={cursor}");
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        }

        using (var operationTimeline = await owner.GetAsync(
                   $"/api/operations/{operationId}/timeline?limit=50"))
        {
            Assert.Equal(HttpStatusCode.OK, operationTimeline.StatusCode);
            using var body = JsonDocument.Parse(await operationTimeline.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items").EnumerateArray().ToArray();
            var created = items.First(item =>
                item.GetProperty("eventType").GetString() == "operation.created");
            var links = created.GetProperty("links").EnumerateArray().ToArray();
            Assert.Contains(links, link =>
                link.GetProperty("type").GetString() == "operation"
                && link.GetProperty("id").GetString() == operationId);
        }

        // A viewer without operations.read is denied the view routes.
        using (var createViewer = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
                   new
                   {
                       displayName = "views viewer",
                       loginName = "viewsviewer",
                       password = "viewsviewer-pass-12345",
                       roles = new[] { "viewer" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
        }

        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "viewsviewer", "viewsviewer-pass-12345");
        foreach (var path in new[]
                 {
                     "/api/operations/today",
                     "/api/operations/overdue",
                     "/api/operations/decisions",
                 })
        {
            using var allowed = await viewer.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        // Remove the viewer from the organization; the routes then deny access.
        using (var listMembers = await owner.GetAsync(
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/members"))
        {
            using var body = JsonDocument.Parse(await listMembers.Content.ReadAsStringAsync());
            var viewerId = body.RootElement.GetProperty("members").EnumerateArray()
                .First(member => member.GetProperty("loginName").GetString() == "viewsviewer")
                .GetProperty("userId").GetString()!;
            using var removeMember = await SendNetworkAsync(
                owner,
                HttpMethod.Delete,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/members/{viewerId}",
                null,
                csrf);
            Assert.Equal(HttpStatusCode.NoContent, removeMember.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await viewer.GetAsync("/api/operations/today")).StatusCode);
    }

    [Fact]
    public async Task Removing_an_organization_purges_its_operations_data_and_keeps_other_organizations()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string localOrg;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            localOrg = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        string secondOrg;
        using (var created = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Removed operations org" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            secondOrg = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var switchOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = secondOrg },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        foreach (var organization in new[] { secondOrg, localOrg })
        {
            using var switchOrg = await SendNetworkAsync(
                owner,
                HttpMethod.Put,
                "/api/organizations/active",
                new { organizationId = organization },
                csrf);
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
            using var import = await SendNetworkAsync(
                owner,
                HttpMethod.Post,
                "/api/operations/definition-samples/import",
                new { sampleKey = "professional-services", version = "v1" },
                csrf,
                $"import-{organization}");
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
            using var create = await SendNetworkAsync(
                owner,
                HttpMethod.Post,
                "/api/operations",
                new
                {
                    operationTypeKey = "engagement",
                    title = $"Engagement {organization}",
                    fields = new { engagement_summary = "Intake", service_line = "advisory" },
                },
                csrf,
                $"op-{organization}");
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        using (var switchSecond = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = secondOrg },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchSecond.StatusCode);
        }

        var calendarPath = Path.Combine(data.Path, "calendar.db");
        Assert.True(File.Exists(calendarPath));
        var calendarStore = new CalendarStore(calendarPath);
        foreach (var organization in new[] { secondOrg, localOrg })
        {
            var calendar = calendarStore.CreateCalendar(
                CalendarTestSupport.SharedCalendar(
                    organizationId: organization,
                    calendarId: organization == secondOrg ? "cal_removed" : "cal_kept"));
            _ = calendarStore.CreateEvent(
                CalendarTestSupport.EventRecord(
                    calendar,
                    eventId: organization == secondOrg ? "cevt_removed" : "cevt_kept"),
                BaseTime);
        }

        using (var remove = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{secondOrg}/remove",
                   new { },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, remove.StatusCode);
        }

        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        Assert.Empty(store.ListOperations(secondOrg));
        Assert.Empty(store.ListOperationTypes(secondOrg));
        Assert.Empty(store.ListOrganizationTimelinePage(secondOrg).Items);
        Assert.Empty(ReadColumnWhere(
            Path.Combine(data.Path, "operations.db"),
            "organization_id",
            "operation_timeline",
            secondOrg));
        Assert.NotEmpty(store.ListOperations(localOrg));
        Assert.NotEmpty(store.ListOrganizationTimelinePage(localOrg).Items);
        Assert.Empty(calendarStore.ListCalendars(secondOrg));
        Assert.Null(calendarStore.GetEvent(secondOrg, "cevt_removed", includeCancelled: true));
        Assert.NotEmpty(calendarStore.ListCalendars(localOrg));
        Assert.NotNull(calendarStore.GetEvent(localOrg, "cevt_kept"));
    }

    private static void ImportSample(OperationsStore store, string organizationId)
    {
        var catalog = new OperationsSampleCatalog(RepositoryPath("samples"));
        var sample = catalog.Find("professional-services", "v1")
            ?? throw new InvalidOperationException("Professional services sample was not found.");
        var now = BaseTime;
        foreach (var draft in sample.OperationTypes)
        {
            store.CreateOperationTypeDraft(organizationId, draft, now);
            store.PublishOperationType(organizationId, draft.TypeKey, 1, now);
        }

        foreach (var draft in sample.RecordTypes)
        {
            store.CreateRecordTypeDraft(organizationId, draft, now);
            store.PublishRecordType(organizationId, draft.TypeKey, 1, now);
        }
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static IReadOnlyList<string> ReadColumn(
        string databasePath,
        string column,
        string table)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM {table};";
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static IReadOnlyList<string> ReadColumns(
        string databasePath,
        string column,
        string table) =>
        ReadColumn(databasePath, column, table).Distinct(StringComparer.Ordinal).ToArray();

    private static IReadOnlyList<string> ReadColumnWhere(
        string databasePath,
        string column,
        string table,
        string value)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM {table} WHERE {column} = $value;";
        command.Parameters.AddWithValue("$value", value);
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartLocalAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new System.Net.CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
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
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-operations-phase1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
