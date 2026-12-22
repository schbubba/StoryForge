using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>P3.1 business event log, producers, query API and SSE stream.</summary>
public sealed class OperationsEventsTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");

    [Fact]
    public void Domain_mutations_append_safe_events_and_query_pages_by_cursor()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        PublishTypes(store, "org_a", now);

        var operation = store.CreateOperation(
            "org_a",
            "engagement",
            null,
            "Acme confidential",
            "Secret description",
            "normal",
            null,
            null,
            Json("{}"),
            Owner,
            now);
        store.UpdateOperation(
            "org_a",
            operation.OperationId,
            new OperationUpdateInput("Acme renamed", null, "high", null, null, null),
            operation.UpdatedAt,
            Owner,
            now.AddSeconds(1));
        store.TransitionOperation(
            "org_a",
            operation.OperationId,
            "active",
            null,
            Owner,
            now.AddSeconds(2));
        store.CloseOperation(
            "org_a",
            operation.OperationId,
            "delivered",
            null,
            Owner,
            now.AddSeconds(3));
        var cancelled = store.CreateOperation(
            "org_a", "engagement", null, "Cancel me", null, null, null, null,
            Json("{}"), Owner, now.AddSeconds(4));
        store.CancelOperation(
            "org_a",
            cancelled.OperationId,
            "client_withdrew",
            cancelled.UpdatedAt,
            Owner,
            now.AddSeconds(5));

        var record = store.CreateRecord(
                "org_a",
                operation.OperationId,
                "note",
                null,
                null,
                Json("{}"),
                null,
                null,
                Owner,
                now.AddSeconds(6))!
            .Snapshot.Record;
        store.UpdateRecord(
            "org_a",
            operation.OperationId,
            record.RecordId,
            Json("{}"),
            "active",
            null,
            record.UpdatedAt,
            Owner,
            now.AddSeconds(7));

        var party = store.CreateParty(
            "org_a",
            "Client secret name",
            "person",
            "secret@example.com",
            null,
            Owner,
            now.AddSeconds(8));
        store.UpdateParty(
            "org_a",
            party.PartyId,
            "Client renamed",
            null,
            "",
            null,
            party.UpdatedAt,
            Owner,
            now.AddSeconds(9));

        var team = store.CreateTeam(
            "org_a", "Secret team", null, ["user_a"], Owner, now.AddSeconds(10)).Current;
        var teamUpdated = store.UpdateTeam(
            "org_a",
            team.TeamId,
            "Support desk",
            null,
            ["user_b"],
            membersSpecified: true,
            team.UpdatedAt,
            Owner,
            now.AddSeconds(11))!.Current;
        store.DisableTeam(
            "org_a", team.TeamId, teamUpdated.UpdatedAt, Owner, now.AddSeconds(12));

        var queue = store.CreateQueue(
            "org_a", "Queue", null, ["user_a"], Owner, now.AddSeconds(13)).Current;
        store.DisableQueue(
            "org_a", queue.QueueId, queue.UpdatedAt, Owner, now.AddSeconds(14));

        var commitment = store.CreateCommitment(
            "org_a",
            operation.OperationId,
            "delivery",
            "Deliver secret",
            now.AddHours(1),
            null,
            null,
            "UTC",
            null,
            Owner,
            now.AddSeconds(15))!.Current;
        var dueChanged = store.ChangeCommitmentDue(
            "org_a",
            operation.OperationId,
            commitment.CommitmentId,
            new CommitmentDueInput(now.AddHours(2), null, null, "UTC"),
            commitment.UpdatedAt,
            Owner,
            now.AddSeconds(16))!.Current;
        store.FulfillCommitment(
            "org_a",
            operation.OperationId,
            dueChanged.CommitmentId,
            dueChanged.UpdatedAt,
            Owner,
            now.AddSeconds(17));
        var secondCommitment = store.CreateCommitment(
            "org_a",
            operation.OperationId,
            "response",
            null,
            now.AddHours(3),
            null,
            null,
            "UTC",
            null,
            Owner,
            now.AddSeconds(18))!.Current;
        store.CancelCommitment(
            "org_a",
            operation.OperationId,
            secondCommitment.CommitmentId,
            "superseded",
            secondCommitment.UpdatedAt,
            Owner,
            now.AddSeconds(19));

        var link = store.CreateOperationLink(
            "org_a",
            operation.OperationId,
            "project_context",
            "project",
            "project_1",
            "user_owner",
            Owner,
            now.AddSeconds(20))!;
        store.RemoveOperationLink(
            "org_a",
            operation.OperationId,
            link.Link.LinkId,
            "no_longer_needed",
            Owner,
            now.AddSeconds(21));

        var events = store.ListBusinessEvents("org_a");
        foreach (var type in new[]
                 {
                     "operation.created",
                     "operation.updated",
                     "operation.state_changed",
                     "operation.closed",
                     "operation.cancelled",
                     "record.created",
                     "record.updated",
                     "party.created",
                     "party.updated",
                     "team.created",
                     "team.updated",
                     "team.disabled",
                     "queue.created",
                     "queue.disabled",
                     "commitment.created",
                     "commitment.due_changed",
                     "commitment.fulfilled",
                     "commitment.cancelled",
                     "operation.link.created",
                     "operation.link.removed",
                 })
        {
            Assert.Contains(events, item => item.EventType == type);
        }

        var created = Assert.Single(
            events,
            item => item.EventType == "operation.created"
                && item.SubjectId == operation.OperationId);
        Assert.Equal("operation", created.SubjectType);
        Assert.Equal("internal", created.Source);
        Assert.StartsWith("evt_", created.EventId);
        Assert.StartsWith("cmd:", created.EventKey);
        Assert.Contains("\"state\":\"intake\"", created.PayloadJson);

        var linkEvent = Assert.Single(
            events,
            item => item.EventType == "operation.link.created");
        Assert.Equal("operation", linkEvent.SubjectType);
        Assert.Equal(operation.OperationId, linkEvent.SubjectId);
        Assert.Contains("\"targetType\":\"project\"", linkEvent.PayloadJson);

        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var dump = connection.CreateCommand();
            dump.CommandText = """
                SELECT event_type, payload_json FROM business_events
                WHERE organization_id = 'org_a';
                """;
            using var reader = dump.ExecuteReader();
            while (reader.Read())
            {
                var payload = reader.GetString(1);
                Assert.DoesNotContain("Acme", payload, StringComparison.Ordinal);
                Assert.DoesNotContain("Secret", payload, StringComparison.Ordinal);
                Assert.DoesNotContain("secret@example.com", payload, StringComparison.Ordinal);
                Assert.DoesNotContain("Deliver secret", payload, StringComparison.Ordinal);
            }

            using var tamper = connection.CreateCommand();
            tamper.CommandText = """
                UPDATE business_events SET event_type = 'operation.tampered'
                WHERE organization_id = 'org_a';
                """;
            Assert.Throws<SqliteException>(() => tamper.ExecuteNonQuery());

            using var erase = connection.CreateCommand();
            erase.CommandText = """
                DELETE FROM business_events WHERE organization_id = 'org_a';
                """;
            Assert.Throws<SqliteException>(() => erase.ExecuteNonQuery());
        }

        Assert.Empty(store.ListBusinessEvents("org_b"));
        Assert.Throws<OperationsValidationException>(() =>
            store.ListBusinessEventsPage("org_a", source: "webhook"));
        Assert.Throws<OperationsValidationException>(() =>
            store.ListBusinessEventsPage(
                "org_a",
                occurredAfter: now.AddHours(1),
                occurredBefore: now));

        // Cursor pagination walks the whole log once, in append order.
        var first = store.ListBusinessEventsPage("org_a", limit: 2);
        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var seen = first.Items.Select(item => item.Sequence).ToList();
        var cursor = first.NextCursor;
        while (cursor is not null)
        {
            Assert.True(BusinessEventCursor.TryDecode(cursor, out var sequence));
            var page = store.ListBusinessEventsPage(
                "org_a", afterSequence: sequence, limit: 2);
            seen.AddRange(page.Items.Select(item => item.Sequence));
            cursor = page.NextCursor;
        }

        Assert.Equal(events.Select(item => item.Sequence), seen);
        Assert.Equal(events.Count, seen.Distinct().Count());

        Assert.Equal(
            events.Count(item => item.EventType == "operation.created"),
            store.ListBusinessEventsPage(
                "org_a", eventType: "operation.created").Items.Count);
        Assert.Equal(
            events.Count(item => item.EventType == "operation.created"),
            store.ListBusinessEventsPage("org_a", eventType: "operation.created")
                .Items.Count);
        Assert.All(
            store.ListBusinessEventsPage(
                    "org_a", subjectType: "operation", subjectId: operation.OperationId)
                .Items,
            item => Assert.Equal("operation", item.SubjectType));
        Assert.All(
            store.ListBusinessEventsPage("org_a", source: "internal").Items,
            item => Assert.Equal("internal", item.Source));
        Assert.Empty(
            store.ListBusinessEventsPage("org_a", occurredBefore: now.AddHours(-1)).Items);
        Assert.NotEmpty(
            store.ListBusinessEventsPage("org_a", occurredAfter: now.AddMinutes(-1)).Items);

        // A failed mutation writes no event.
        var beforeFailure = store.ListBusinessEvents("org_a").Count;
        Assert.Throws<OperationsConflictException>(() => store.CancelOperation(
            "org_a",
            operation.OperationId,
            "late",
            null,
            Owner,
            now.AddSeconds(30)));
        Assert.Equal(beforeFailure, store.ListBusinessEvents("org_a").Count);
    }

    [Fact]
    public void Work_item_run_and_outbox_producers_dedupe_and_count_duplicates()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        PublishTypes(store, "org_a", now);
        var operation = store.CreateOperation(
            "org_a", "engagement", null, "Engagement", null, null, null, null,
            Json("{}"), Owner, now);

        var item = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task", "Secret work item title", null, "normal",
                operation.OperationId, null, null, null, null),
            Owner,
            now.AddSeconds(1)).Current;
        var assigned = store.AssignWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_a",
            null,
            null,
            Owner,
            now.AddSeconds(2))!.Current;
        store.ReassignWorkItem(
            "org_a",
            assigned.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_b",
            assigned.UpdatedAt,
            assigned.Version,
            Owner,
            now.AddSeconds(3));
        var updated = store.UpdateWorkItem(
            "org_a",
            item.WorkItemId,
            new WorkItemUpdateInput(
                null, "Secret renamed title", null, "high", null, false, null, false,
                null, null, false),
            null,
            null,
            Owner,
            now.AddSeconds(4))!.Current;

        var blocker = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Blocker", null, null, operation.OperationId,
                null, null, null, null),
            Owner,
            now.AddSeconds(5)).Current;
        var withDependency = store.AddWorkItemDependency(
            "org_a",
            updated.WorkItemId,
            blocker.WorkItemId,
            updated.UpdatedAt,
            updated.Version,
            Owner,
            now.AddSeconds(6))!.Current;
        var progress = store.TransitionWorkItem(
            "org_a",
            withDependency.WorkItemId,
            WorkItemStates.InProgress,
            null,
            withDependency.UpdatedAt,
            withDependency.Version,
            Owner,
            now.AddSeconds(7))!.Current;
        var withoutDependency = store.RemoveWorkItemDependency(
            "org_a",
            progress.WorkItemId,
            blocker.WorkItemId,
            progress.UpdatedAt,
            progress.Version,
            Owner,
            now.AddSeconds(8))!.Current;
        var decision = store.CreateWorkItemDecision(
            "org_a",
            withoutDependency.WorkItemId,
            "Approve the secret prompt?",
            null,
            null,
            null,
            withoutDependency.UpdatedAt,
            withoutDependency.Version,
            Owner,
            now.AddSeconds(9))!.Decision;
        var recorded = store.RecordWorkItemDecision(
            "org_a",
            withoutDependency.WorkItemId,
            decision.DecisionId,
            DecisionOutcomes.Approved,
            "secret note text",
            null,
            null,
            Owner,
            now.AddSeconds(10))!.CurrentWorkItem;
        store.CompleteWorkItem(
            "org_a",
            recorded.WorkItemId,
            recorded.UpdatedAt,
            recorded.Version,
            Owner,
            now.AddSeconds(11));
        var cancelledItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Cancel", null, null, operation.OperationId,
                null, null, null, null),
            Owner,
            now.AddSeconds(12)).Current;
        store.CancelWorkItem(
            "org_a",
            cancelledItem.WorkItemId,
            "not_needed",
            cancelledItem.UpdatedAt,
            cancelledItem.Version,
            Owner,
            now.AddSeconds(13));

        var request = new OutboxRunRequestInput(
            "project_1",
            "example-story",
            "1.0.0",
            "{}",
            null,
            null,
            null,
            "req-events-1",
            "human",
            "user_owner",
            "owner",
            "user_owner",
            null,
            null,
            ["read", "run"]);
        var created = store.CreateWorkItemRunRequest(
            "org_a", item.WorkItemId, request, Owner, now.AddSeconds(14));
        Assert.NotNull(created);
        var claimed = Assert.Single(store.ClaimDueOutboxRequests(
            "dispatcher_a", now.AddSeconds(44), now.AddSeconds(15)));
        Assert.NotNull(store.CompleteOutboxDispatch(
            "org_a",
            claimed.OutboxId,
            "dispatcher_a",
            "run_1",
            now.AddSeconds(16)));
        store.RecordRunObserved(
            "org_a",
            "run_1",
            1,
            "project_1",
            "run.queued",
            WorkflowRunStatuses.Queued,
            null,
            now.AddSeconds(17),
            now.AddSeconds(17));
        Assert.Equal(
            0,
            store.GetBusinessEventDuplicateCount("org_a", "run:run_1:1"));
        var queuedCount = store.ListBusinessEvents(
            "org_a", eventType: "run.queued").Count;
        var replay = store.RecordRunObserved(
            "org_a",
            "run_1",
            1,
            "project_1",
            "run.queued",
            WorkflowRunStatuses.Queued,
            null,
            now.AddSeconds(17),
            now.AddSeconds(18));
        Assert.False(replay.Created);
        Assert.Equal(queuedCount, store.ListBusinessEvents(
            "org_a", eventType: "run.queued").Count);
        Assert.Equal(
            1,
            store.GetBusinessEventDuplicateCount("org_a", "run:run_1:1"));
        store.RecordRunObserved(
            "org_a",
            "run_1",
            2,
            "project_1",
            "step.started",
            null,
            null,
            now.AddSeconds(19),
            now.AddSeconds(19));
        store.RecordRunObserved(
            "org_a",
            "run_1",
            3,
            "project_1",
            "run.succeeded",
            WorkflowRunStatuses.Succeeded,
            null,
            now.AddSeconds(20),
            now.AddSeconds(20));
        store.SyncObservedRunState(
            "org_a",
            "run_1",
            "project_1",
            WorkflowRunStatuses.Succeeded,
            null,
            4,
            now.AddSeconds(21));

        var failing = store.CreateWorkItemRunRequest(
            "org_a",
            item.WorkItemId,
            new OutboxRunRequestInput(
                "project_1",
                "example-story",
                "1.0.0",
                "{}",
                null,
                null,
                null,
                "req-events-2",
                "human",
                "user_owner",
                "owner",
                "user_owner",
                null,
                null,
                ["read", "run"]),
            Owner,
            now.AddSeconds(22));
        Assert.NotNull(failing);
        var attempt = Assert.Single(store.ClaimDueOutboxRequests(
            "dispatcher_b", now.AddSeconds(60), now.AddSeconds(23)));
        var retry = store.FailOutboxDispatch(
            "org_a",
            attempt.OutboxId,
            "dispatcher_b",
            "The host service is unavailable with a secret detail.",
            retryable: true,
            maxAttempts: 5,
            now.AddSeconds(24),
            now.AddSeconds(24));
        Assert.NotNull(retry);
        Assert.False(retry!.Final);

        var events = store.ListBusinessEvents("org_a");
        foreach (var type in new[]
                 {
                     "work_item.created",
                     "work_item.updated",
                     "work_item.status_changed",
                     "work_item.assigned",
                     "work_item.reassigned",
                     "work_item.completed",
                     "work_item.cancelled",
                     "work_item.dependency_added",
                     "work_item.dependency_removed",
                     "work_item.decision_requested",
                     "decision.recorded",
                     "work_item.run_requested",
                     "work_item.run_dispatched",
                     "operation.run.dispatched",
                     "outbox.dispatch.failed",
                     "run.queued",
                     "run.succeeded",
                     "run.reconciled",
                 })
        {
            Assert.Contains(events, item => item.EventType == type);
        }

        Assert.DoesNotContain(events, item => item.EventType == "step.started");
        var queuedEvent = Assert.Single(events, item => item.EventType == "run.queued");
        Assert.Equal("run", queuedEvent.SubjectType);
        Assert.Equal("run_1", queuedEvent.SubjectId);
        Assert.Equal("run", queuedEvent.Source);
        Assert.Equal("run:run_1:1", queuedEvent.EventKey);
        var reconciled = Assert.Single(
            events, item => item.EventType == "run.reconciled");
        Assert.Equal("run:run_1:reconcile:4", reconciled.EventKey);

        var dispatched = Assert.Single(
            events, item => item.EventType == "operation.run.dispatched");
        Assert.Equal("operation", dispatched.SubjectType);
        Assert.Equal(operation.OperationId, dispatched.SubjectId);
        Assert.Equal(
            2,
            events.Count(item => item.EventType == "work_item.run_requested"));
        var requested = Assert.Single(
            events,
            item => item.EventType == "work_item.run_requested"
                && item.CorrelationId == "req-events-1");
        Assert.Equal("req-events-1", requested.CorrelationId);
        var failure = Assert.Single(
            events, item => item.EventType == "outbox.dispatch.failed");
        Assert.Equal("system", failure.Source);
        Assert.Equal("work_item", failure.SubjectType);
        Assert.Equal(item.WorkItemId, failure.SubjectId);
        Assert.Equal("req-events-2", failure.CorrelationId);
        Assert.Contains("\"final\":false", failure.PayloadJson);
        Assert.Contains("\"attempts\":1", failure.PayloadJson);
        Assert.Contains("\"reasonCode\":\"retryable_failure\"", failure.PayloadJson);

        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var dump = connection.CreateCommand();
            dump.CommandText = "SELECT payload_json FROM business_events;";
            using var reader = dump.ExecuteReader();
            while (reader.Read())
            {
                var payload = reader.GetString(0);
                Assert.DoesNotContain("Secret", payload, StringComparison.Ordinal);
                Assert.DoesNotContain("secret note", payload, StringComparison.Ordinal);
                Assert.DoesNotContain("unavailable", payload, StringComparison.Ordinal);
            }
        }

        Assert.Single(store.ListBusinessEventDuplicates("org_a", "run:run_1:1"));
        store.PurgeOrganization("org_a");
        Assert.Empty(store.ListBusinessEvents("org_a"));
        Assert.Empty(store.ListBusinessEventDuplicates("org_a"));
    }

    [Fact]
    public void Payload_validator_and_cursor_enforce_the_approved_limits()
    {
        BusinessEventPayloadValidator.Validate(
            """{"state":"queued","count":2,"ok":true,"ids":["a","b"],"ref":{"id":"x"}}""");
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate("[]"));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate("""{"title":"free text"}"""));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate(
                "{" + string.Join(",", Enumerable.Range(0, 25).Select(index =>
                    $"\"k{index}\":\"v\"")) + "}"));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate(
                "{" + "\"items\":[" + string.Join(",", Enumerable.Repeat("\"s\"", 17)) + "]}"));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate(
                $$"""{"text":"{{new string('a', 257)}}"}"""));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate("""{"deep":{"deeper":{"x":"y"}}}"""));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate(
                """{"blob":" """ + new string('x', 4100) + "\"}"));
        Assert.Throws<OperationsValidationException>(() =>
            BusinessEventPayloadValidator.Validate("""{"line":"a\nb"}"""));

        var cursor = BusinessEventCursor.Encode(42);
        Assert.DoesNotContain("42", cursor);
        Assert.True(BusinessEventCursor.TryDecode(cursor, out var sequence));
        Assert.Equal(42, sequence);
        Assert.False(BusinessEventCursor.TryDecode("not-a-cursor", out _));
        Assert.False(BusinessEventCursor.TryDecode("", out _));
    }

    [Fact]
    public async Task Events_api_filters_pages_and_replays_the_stream_after_last_event_id()
    {
        using var data = new TempDirectory();
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });
        using var client = server.CreateClient();
        using (var import = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   idempotencyKey: "events-import-1"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        var operationIds = new List<string>();
        for (var index = 0; index < 3; index++)
        {
            using var create = await SendAsync(
                client,
                HttpMethod.Post,
                "/api/operations",
                new
                {
                    operationTypeKey = "engagement",
                    title = $"Acme secret title {index}",
                    fields = new
                    {
                        engagement_summary = "Intake",
                        service_line = "advisory",
                    },
                },
                idempotencyKey: $"events-op-{index}");
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            operationIds.Add(body.RootElement.GetProperty("operationId").GetString()!);
        }

        using (var filtered = await client.GetAsync(
                   $"/api/operations/events?type=operation.created&subjectType=operation&subjectId={operationIds[0]}"))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            var text = await filtered.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Acme", text, StringComparison.Ordinal);
            using var body = JsonDocument.Parse(text);
            var item = Assert.Single(
                body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("operation.created", item.GetProperty("eventType").GetString());
            Assert.Equal("operation", item.GetProperty("subjectType").GetString());
            Assert.Equal(operationIds[0], item.GetProperty("subjectId").GetString());
            Assert.Equal("internal", item.GetProperty("source").GetString());
            Assert.Equal(
                "intake",
                item.GetProperty("payload").GetProperty("state").GetString());
            Assert.False(item.TryGetProperty("eventKey", out _));
            Assert.True(item.TryGetProperty("sequence", out _));
            Assert.True(item.TryGetProperty("eventId", out _));
            Assert.True(item.TryGetProperty("occurredAt", out _));
        }

        long firstSequence;
        using (var firstPage = await client.GetAsync(
                   "/api/operations/events?type=operation.created&limit=1"))
        {
            Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
            using var body = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            firstSequence = items[0].GetProperty("sequence").GetInt64();
            var nextCursor = body.RootElement.GetProperty("nextCursor").GetString();
            Assert.False(string.IsNullOrWhiteSpace(nextCursor));
            Assert.DoesNotContain(firstSequence.ToString(), nextCursor!);
            using var secondPage = await client.GetAsync(
                $"/api/operations/events?type=operation.created&limit=2&cursor={nextCursor}");
            Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
            using var secondBody = JsonDocument.Parse(
                await secondPage.Content.ReadAsStringAsync());
            var secondItems = secondBody.RootElement.GetProperty("items");
            Assert.Equal(2, secondItems.GetArrayLength());
            Assert.All(
                secondItems.EnumerateArray(),
                item => Assert.True(item.GetProperty("sequence").GetInt64() > firstSequence));
        }

        using (var badCursor = await client.GetAsync(
                   "/api/operations/events?cursor=not-a-cursor"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);
        }

        using (var badSource = await client.GetAsync(
                   "/api/operations/events?source=webhook"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badSource.StatusCode);
        }

        using (var badLimit = await client.GetAsync(
                   "/api/operations/events?limit=0"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);
        }

        using (var badTime = await client.GetAsync(
                   "/api/operations/events?occurredAfter=yesterday"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badTime.StatusCode);
        }

        long lastSequence;
        string firstEventId;
        using (var all = await client.GetAsync(
                   "/api/operations/events?type=operation.created"))
        {
            using var body = JsonDocument.Parse(await all.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items");
            Assert.Equal(3, items.GetArrayLength());
            firstEventId = items[0].GetProperty("eventId").GetString()!;
            lastSequence = items[2].GetProperty("sequence").GetInt64();
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var streamRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/operations/events/stream");
        streamRequest.Headers.TryAddWithoutValidation(
            "Last-Event-ID", firstSequence.ToString());
        using var streamResponse = await client.SendAsync(
            streamRequest, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, streamResponse.StatusCode);
        Assert.Equal(
            "text/event-stream",
            streamResponse.Content.Headers.ContentType?.MediaType);
        var buffer = new StringBuilder();
        using (var stream = await streamResponse.Content.ReadAsStreamAsync(cts.Token))
        {
            var bytes = new byte[1024];
            while (!cts.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(bytes, cts.Token);
                if (read == 0)
                {
                    break;
                }

                buffer.Append(Encoding.UTF8.GetString(bytes, 0, read));
                if (buffer.ToString().Contains($"id: {lastSequence}", StringComparison.Ordinal)
                    && buffer.ToString().Contains(operationIds[2], StringComparison.Ordinal))
                {
                    break;
                }
            }
        }

        cts.Cancel();
        var streamed = buffer.ToString();
        Assert.Contains($"id: {lastSequence}", streamed, StringComparison.Ordinal);
        Assert.Contains(operationIds[2], streamed, StringComparison.Ordinal);
        Assert.DoesNotContain(firstEventId, streamed, StringComparison.Ordinal);
    }

    private static void PublishTypes(
        OperationsStore store,
        string organizationId,
        DateTimeOffset now)
    {
        var operationDraft = new OperationTypeDefinitionDraft(
            "engagement",
            "Engagement",
            null,
            new OperationTypeDefinitionSchema(
                "intake",
                ["intake", "active", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["intake"] = ["active", "closed", "cancelled"],
                    ["active"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [],
                [],
                null,
                null,
                null));
        var operationType = store.CreateOperationTypeDraft(
            organizationId, operationDraft, now);
        store.PublishOperationType(
            organizationId, operationDraft.TypeKey, operationType.Version, now);

        var recordDraft = new RecordTypeDefinitionDraft(
            "note",
            "Note",
            null,
            new RecordTypeDefinitionSchema(
                "draft",
                ["draft", "active"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["draft"] = ["active"],
                    ["active"] = [],
                },
                [new OperationsFieldDefinition("summary", "text")],
                []));
        var recordType = store.CreateRecordTypeDraft(organizationId, recordDraft, now);
        store.PublishRecordType(
            organizationId, recordDraft.TypeKey, recordType.Version, now);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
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
                "storyforge-operations-events-" + Guid.NewGuid().ToString("N"));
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
