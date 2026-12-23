using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>P2.2 outbox dispatch, run observation, reconciliation and visibility.</summary>
public sealed class OperationsRunOutboxTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");

    [Fact]
    public void Outbox_and_inbox_are_restart_safe_idempotent_and_reconcile_states()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        Assert.Equal(14, store.SchemaVersion);
        var now = DateTimeOffset.UtcNow;
        var (operation, workItem) = CreateOperationAndWorkItem(store, "org_a", now);
        var request = Input("project_1", "example-story", "1.0.0", "req-1");

        var first = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            request,
            Owner,
            now);
        Assert.NotNull(first);
        Assert.True(first!.Created);
        Assert.Equal("pending", first.Request.Status);
        Assert.Equal(operation.OperationId, first.Request.OperationId);
        Assert.Equal(workItem.WorkItemId, first.Request.WorkItemId);
        Assert.Equal("req-1", first.Request.RequestKey);

        var repeat = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            request,
            Owner,
            now.AddSeconds(1));
        Assert.NotNull(repeat);
        Assert.False(repeat!.Created);
        Assert.Equal(first.Request.OutboxId, repeat.Request.OutboxId);

        Assert.Throws<OperationsConflictException>(() =>
            store.CreateWorkItemRunRequest(
                "org_a",
                workItem.WorkItemId,
                Input("project_1", "other-workflow", "1.0.0", "req-1"),
                Owner,
                now.AddSeconds(2)));
        Assert.Null(store.CreateWorkItemRunRequest(
            "org_b",
            workItem.WorkItemId,
            request,
            Owner,
            now));
        Assert.Null(store.CreateWorkItemRunRequest(
            "org_a",
            "wi_missing",
            request,
            Owner,
            now));

        Assert.Contains(
            store.ListWorkItemEvents("org_a", workItem.WorkItemId),
            item => item.EventType == "work_item.run_requested");

        var claimed = store.ClaimDueOutboxRequests(
            "dispatcher_a",
            now.AddSeconds(30),
            now.AddSeconds(3));
        var claimedRequest = Assert.Single(claimed);
        Assert.Equal(first.Request.OutboxId, claimedRequest.OutboxId);
        Assert.Equal(OperationsOutboxStatuses.Dispatching, claimedRequest.Status);
        Assert.Equal(1, claimedRequest.Attempts);
        Assert.Empty(store.ClaimDueOutboxRequests(
            "dispatcher_b",
            now.AddSeconds(30),
            now.AddSeconds(4)));
        Assert.Null(store.CompleteOutboxDispatch(
            "org_a",
            first.Request.OutboxId,
            "dispatcher_b",
            "run_1",
            now.AddSeconds(5)));

        var completion = store.CompleteOutboxDispatch(
            "org_a",
            first.Request.OutboxId,
            "dispatcher_a",
            "run_1",
            now.AddSeconds(5));
        Assert.NotNull(completion);
        Assert.Equal("run_1", completion!.Request.RunId);
        Assert.Equal(OperationsOutboxStatuses.Dispatched, completion.Request.Status);
        Assert.Equal(2, completion.Links.Count);
        Assert.Contains(
            completion.Links,
            link => link.SourceType == "work_item"
                && link.TargetId == "run_1"
                && link.Relation == "assigned_run");
        Assert.Contains(
            completion.Links,
            link => link.SourceType == "operation"
                && link.SourceId == operation.OperationId
                && link.TargetId == "run_1");
        Assert.Null(store.CompleteOutboxDispatch(
            "org_a",
            first.Request.OutboxId,
            "dispatcher_a",
            "run_1",
            now.AddSeconds(6)));
        Assert.Single(
            store.ListWorkItemEvents("org_a", workItem.WorkItemId),
            item => item.EventType == "work_item.run_dispatched");
        Assert.Single(
            store.ListWorkItemLinks("org_a", workItem.WorkItemId),
            link => link.TargetType == "run" && link.TargetId == "run_1");

        var queued = store.RecordRunObserved(
            "org_a",
            "run_1",
            1,
            "project_1",
            "run.queued",
            WorkflowRunStatuses.Queued,
            null,
            now.AddSeconds(7),
            now.AddSeconds(7));
        Assert.True(queued.Created);
        Assert.Equal(WorkflowRunStatuses.Queued, queued.State!.Status);
        var timelineAfterQueued = store.ListTimeline("org_a", operation.OperationId).Count;
        var replay = store.RecordRunObserved(
            "org_a",
            "run_1",
            1,
            "project_1",
            "run.queued",
            WorkflowRunStatuses.Queued,
            null,
            now.AddSeconds(7),
            now.AddSeconds(8));
        Assert.False(replay.Created);
        Assert.Equal(timelineAfterQueued, store.ListTimeline("org_a", operation.OperationId).Count);

        var waiting = store.RecordRunObserved(
            "org_a",
            "run_1",
            2,
            "project_1",
            "run.waiting_for_approval",
            WorkflowRunStatuses.WaitingForApproval,
            "approve",
            now.AddSeconds(9),
            now.AddSeconds(9));
        Assert.Equal(WorkflowRunStatuses.WaitingForApproval, waiting.State!.Status);
        Assert.Equal("approve", waiting.State.WaitingStepId);
        var operationRun = Assert.Single(store.ListOperationLinkedRuns(
            "org_a",
            operation.OperationId));
        Assert.Equal(WorkflowRunStatuses.WaitingForApproval, operationRun.Status);
        Assert.Equal("approve", operationRun.WaitingStepId);
        var workItemRun = Assert.Single(store.ListWorkItemLinkedRuns(
            "org_a",
            workItem.WorkItemId));
        Assert.Equal("run_1", workItemRun.RunId);
        Assert.Equal(2, workItemRun.LastSequence);
        Assert.NotNull(workItemRun.ObservedAt);
        Assert.Empty(store.ListOperationLinkedRuns("org_b", operation.OperationId));

        store.RecordRunObserved(
            "org_a",
            "run_1",
            3,
            "project_1",
            "run.failed",
            WorkflowRunStatuses.Failed,
            null,
            now.AddSeconds(10),
            now.AddSeconds(10));
        Assert.Equal(
            WorkflowRunStatuses.Failed,
            store.GetObservedRunState("org_a", "run_1")!.Status);

        // Reopening the store keeps links, observed state and request-key
        // idempotency across a host restart.
        var reopened = new OperationsStore(store.DatabasePath);
        Assert.Equal(14, reopened.SchemaVersion);
        var idempotentAfterRestart = reopened.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            request,
            Owner,
            now.AddSeconds(10));
        Assert.NotNull(idempotentAfterRestart);
        Assert.False(idempotentAfterRestart!.Created);
        Assert.Equal(first.Request.OutboxId, idempotentAfterRestart.Request.OutboxId);
        Assert.Equal(
            WorkflowRunStatuses.Failed,
            reopened.GetObservedRunState("org_a", "run_1")!.Status);
        Assert.Single(reopened.ListWorkItemLinkedRuns("org_a", workItem.WorkItemId));

        var failing = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            Input("project_1", "example-story", "1.0.0", "req-2"),
            Owner,
            now.AddSeconds(11));
        Assert.NotNull(failing);
        var lease = store.ClaimDueOutboxRequests(
            "dispatcher_a",
            now.AddSeconds(12),
            now.AddSeconds(12));
        var leaseRequest = Assert.Single(lease);
        Assert.Equal(failing!.Request.OutboxId, leaseRequest.OutboxId);
        // A restarted dispatcher can reclaim after the stale lease expires.
        var reclaimed = reopened.ClaimDueOutboxRequests(
            "dispatcher_b",
            now.AddSeconds(40),
            now.AddSeconds(20));
        var reclaimedRequest = Assert.Single(reclaimed);
        Assert.Equal(2, reclaimedRequest.Attempts);
        var retry = reopened.FailOutboxDispatch(
            "org_a",
            reclaimedRequest.OutboxId,
            "dispatcher_b",
            "The host run service is unavailable.",
            retryable: true,
            maxAttempts: 5,
            now.AddSeconds(21),
            now.AddSeconds(21));
        Assert.NotNull(retry);
        Assert.False(retry!.Final);
        Assert.Equal(OperationsOutboxStatuses.Pending, retry.Request.Status);
        var finalAttempt = Assert.Single(reopened.ClaimDueOutboxRequests(
            "dispatcher_c",
            now.AddSeconds(50),
            now.AddSeconds(22)));
        Assert.Equal(failing.Request.OutboxId, finalAttempt.OutboxId);
        var failed = reopened.FailOutboxDispatch(
            "org_a",
            finalAttempt.OutboxId,
            "dispatcher_c",
            "The workflow or project was not found.",
            retryable: false,
            maxAttempts: 5,
            null,
            now.AddSeconds(23));
        Assert.NotNull(failed);
        Assert.True(failed!.Final);
        Assert.Equal(OperationsOutboxStatuses.Failed, failed.Request.Status);
        var listed = Assert.Single(
            store.ListWorkItemRunRequests("org_a", workItem.WorkItemId),
            item => item.OutboxId == failing.Request.OutboxId);
        Assert.Equal(OperationsOutboxStatuses.Failed, listed.Status);
        Assert.Contains("not found", listed.LastError, StringComparison.Ordinal);

        store.PurgeOrganization("org_a");
        Assert.Empty(store.ListWorkItemRunRequests("org_a", workItem.WorkItemId));
        Assert.Null(store.GetObservedRunState("org_a", "run_1"));
        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var count = connection.CreateCommand();
            count.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM operations_outbox) +
                    (SELECT COUNT(*) FROM operation_run_inbox) +
                    (SELECT COUNT(*) FROM operation_run_states);
                """;
            Assert.Equal(0L, (long)count.ExecuteScalar()!);
        }
    }

    [Fact]
    public void Deferred_outbox_request_is_not_claimable_until_activated()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var (_, workItem) = CreateOperationAndWorkItem(store, "org_a", now);
        var created = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            Input("project_1", "example-story", "1.0.0", "deferred-req"),
            Owner,
            now,
            deferDispatch: true);
        Assert.NotNull(created);
        Assert.Empty(store.ClaimDueOutboxRequests(
            "dispatcher_a",
            now.AddMinutes(1),
            now.AddMinutes(10)));

        var activated = store.ActivateOutboxRequest(
            "org_a",
            created!.Request.OutboxId,
            now.AddMinutes(10));
        Assert.NotNull(activated);
        Assert.True(activated!.NextAttemptAt <= now.AddMinutes(10));
        var claimed = Assert.Single(store.ClaimDueOutboxRequests(
            "dispatcher_a",
            now.AddMinutes(11),
            now.AddMinutes(10)));
        Assert.Equal(created.Request.OutboxId, claimed.OutboxId);
    }

    [Fact]
    public void Observer_forwards_committed_transitions_spools_and_reconciles_missed_events()
    {
        using var data = new TempDirectory();
        var operations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var runsPath = Path.Combine(data.Path, "runs.db");
        var runs = new WorkflowRunStore(runsPath);
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var package = loader.Load(RepositoryPath("workflows/example-story")).Package!;
        var now = DateTimeOffset.UtcNow;
        var (operation, workItem) = CreateOperationAndWorkItem(operations, "org_a", now);
        Assert.NotNull(operations.CreateOperationLink(
            "org_a", operation.OperationId, "assigned_run", "run", "run_1",
            "user_owner", Owner, now));
        Assert.NotNull(operations.CreateWorkItemLink(
            "org_a", workItem.WorkItemId, "assigned_run", "run", "run_1",
            "user_owner", Owner, now));
        Assert.NotNull(operations.CreateOperationLink(
            "org_a", operation.OperationId, "assigned_run", "run", "run_2",
            "user_owner", Owner, now));
        Assert.NotNull(operations.CreateOperationLink(
            "org_a", operation.OperationId, "assigned_run", "run", "run_3",
            "user_owner", Owner, now));

        var observer = new OperationsRunObserver(operations, data.Path);
        runs.AddLifecycleObserver(observer);
        var created = runs.CreateRuns(
            [
                new WorkflowRunSeed(
                    "run_1",
                    package,
                    "{}",
                    null,
                    null,
                    "project_1",
                    null,
                    null,
                    null,
                    OrganizationId: "org_a",
                    RequestKey: "req-1"),
            ]);
        Assert.True(created[0].Created);
        var queued = operations.GetObservedRunState("org_a", "run_1");
        Assert.NotNull(queued);
        Assert.Equal(WorkflowRunStatuses.Queued, queued!.Status);
        Assert.Equal(1, queued.LastSequence);

        runs.Transition(
            "run_1",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });
        var waiting = operations.GetObservedRunState("org_a", "run_1");
        Assert.Equal(WorkflowRunStatuses.WaitingForApproval, waiting!.Status);
        Assert.Equal("approve", waiting.WaitingStepId);
        var linkedWaiting = Assert.Single(operations.ListOperationLinkedRuns(
            "org_a",
            operation.OperationId),
            item => item.RunId == "run_1");
        Assert.Equal(WorkflowRunStatuses.WaitingForApproval, linkedWaiting.Status);
        Assert.Equal("approve", linkedWaiting.WaitingStepId);

        runs.Transition(
            "run_1",
            WorkflowRunStatuses.Failed,
            "step failed",
            "run.failed",
            new { diagnostics = new[] { "step failed" }, invalidInput = false });
        var failed = operations.GetObservedRunState("org_a", "run_1");
        Assert.Equal(WorkflowRunStatuses.Failed, failed!.Status);
        Assert.Null(failed.WaitingStepId);

        var spoolLine = JsonSerializer.Serialize(
            new
            {
                organizationId = "org_a",
                runId = "run_spool",
                sequence = 1L,
                projectId = "project_1",
                eventType = "run.queued",
                status = WorkflowRunStatuses.Queued,
                waitingStepId = (string?)null,
                occurredAt = DateTimeOffset.UtcNow,
            },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        File.WriteAllText(observer.SpoolPath, spoolLine + Environment.NewLine);
        var replayed = observer.ReplaySpool();
        Assert.Equal(1, replayed);
        Assert.False(File.Exists(observer.SpoolPath));
        Assert.Equal(
            WorkflowRunStatuses.Queued,
            operations.GetObservedRunState("org_a", "run_spool")!.Status);

        // When the operations store fails, the observer spools the committed
        // transition; a later observer replays it into the recovered store.
        var brokenDb = Path.Combine(data.Path, "broken", "operations.db");
        var broken = new OperationsStore(brokenDb);
        File.WriteAllText(brokenDb, "not a sqlite database");
        var spoolDirectory = Path.Combine(data.Path, "failure-spool");
        var failingObserver = new OperationsRunObserver(broken, spoolDirectory);
        failingObserver.RunTransitionCommitted(new WorkflowRunLifecycleNotification(
            "run_failed_store",
            "org_a",
            "project_1",
            WorkflowRunStatuses.Queued,
            null,
            1,
            "run.queued",
            "{\"status\":\"queued\"}",
            DateTimeOffset.UtcNow));
        Assert.True(File.Exists(failingObserver.SpoolPath));
        Assert.Single(File.ReadAllLines(failingObserver.SpoolPath));
        var recoveringObserver = new OperationsRunObserver(operations, spoolDirectory);
        Assert.Equal(1, recoveringObserver.ReplaySpool());
        Assert.False(File.Exists(recoveringObserver.SpoolPath));
        Assert.Equal(
            WorkflowRunStatuses.Queued,
            operations.GetObservedRunState("org_a", "run_failed_store")!.Status);

        // A second store writes run transitions with no observer attached, as
        // when the host missed events while operations storage was unavailable.
        var offline = new WorkflowRunStore(runsPath);
        offline.CreateRuns(
            [
                new WorkflowRunSeed(
                    "run_2",
                    package,
                    "{}",
                    null,
                    null,
                    "project_2",
                    null,
                    null,
                    null,
                    OrganizationId: "org_a",
                    RequestKey: "req-2"),
                new WorkflowRunSeed(
                    "run_3",
                    package,
                    "{}",
                    null,
                    null,
                    "project_2",
                    null,
                    null,
                    null,
                    OrganizationId: "org_a",
                    RequestKey: "req-3"),
            ]);
        offline.Transition(
            "run_2",
            WorkflowRunStatuses.Running,
            null,
            "run.started",
            new { status = WorkflowRunStatuses.Running });
        offline.Transition(
            "run_2",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });
        offline.Transition(
            "run_2",
            WorkflowRunStatuses.Failed,
            "runtime failed",
            "run.failed",
            new { diagnostics = new[] { "runtime failed" }, invalidInput = false });
        offline.Transition(
            "run_3",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });

        var reconciliation = observer.ReconcileLinkedRuns(runs);
        Assert.True(reconciliation.EventsEnqueued >= 6);
        Assert.Equal(
            WorkflowRunStatuses.Failed,
            operations.GetObservedRunState("org_a", "run_2")!.Status);
        Assert.Equal(
            WorkflowRunStatuses.WaitingForApproval,
            operations.GetObservedRunState("org_a", "run_3")!.Status);
        Assert.Equal(
            "approve",
            operations.GetObservedRunState("org_a", "run_3")!.WaitingStepId);

        using (var connection = new SqliteConnection($"Data Source={operations.DatabasePath}"))
        {
            connection.Open();
            using var stale = connection.CreateCommand();
            stale.CommandText = """
                UPDATE operation_run_states
                SET status = 'queued', waiting_step_id = NULL
                WHERE organization_id = 'org_a' AND run_id = 'run_2';
                """;
            stale.ExecuteNonQuery();
        }

        var synced = observer.ReconcileLinkedRuns(runs);
        Assert.True(synced.StatesSynced >= 1);
        Assert.Equal(
            WorkflowRunStatuses.Failed,
            operations.GetObservedRunState("org_a", "run_2")!.Status);
        var repeated = observer.ReconcileLinkedRuns(runs);
        Assert.Equal(0, repeated.EventsEnqueued);
        Assert.Equal(0, repeated.StatesSynced);

        var operationRuns = operations.ListOperationLinkedRuns("org_a", operation.OperationId);
        Assert.Contains(operationRuns, item =>
            item.RunId == "run_2" && item.Status == WorkflowRunStatuses.Failed);
        Assert.Contains(operationRuns, item =>
            item.RunId == "run_3"
            && item.Status == WorkflowRunStatuses.WaitingForApproval
            && item.WaitingStepId == "approve");
        Assert.Contains(
            operations.ListWorkItemLinkedRuns("org_a", workItem.WorkItemId),
            item => item.RunId == "run_1" && item.Status == WorkflowRunStatuses.Failed);
    }

    [Fact]
    public async Task Network_restart_recovers_outbox_requests_and_missed_run_events_with_complete_timelines()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        string projectId;
        await using (var first = await StartNetworkAsync(data.Path, runtime))
        {
            using var owner = Client(first);
            var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
            projectId = await CreateProjectAsync(owner, csrf, "Restart project");
        }

        const string organizationId = OrganizationIds.LocalOrganization;
        const string actorId = UserIds.LocalOwner;
        var now = DateTimeOffset.UtcNow;
        var operations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var (operation, workItem) = CreateOperationAndWorkItem(
            operations,
            organizationId,
            now);
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var package = loader.Load(RepositoryPath("workflows/example-story")).Package!;
        var runs = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));

        // An in-flight dispatch: the crashed host claimed the request and created
        // the run, but stopped before it recorded the dispatch link.
        var inFlightInput = new OutboxRunRequestInput(
            projectId,
            "example-story",
            "1.0.0",
            "{\"request\":{\"title\":\"In flight\",\"premise\":\"Recovered existing run.\"}}",
            null,
            null,
            null,
            "restart-inflight-1",
            "human",
            actorId,
            "owner",
            actorId,
            null,
            null,
            ["read", "run"]);
        var inFlight = operations.CreateWorkItemRunRequest(
            organizationId,
            workItem.WorkItemId,
            inFlightInput,
            Owner,
            now);
        Assert.NotNull(inFlight);
        var claimed = Assert.Single(operations.ClaimDueOutboxRequests(
            "crashed-host",
            now.AddSeconds(1),
            now));
        Assert.Equal(inFlight!.Request.OutboxId, claimed.OutboxId);
        runs.CreateRuns(
        [
            new WorkflowRunSeed(
                "run_restart_inflight",
                package,
                "{}",
                null,
                null,
                projectId,
                null,
                null,
                null,
                OrganizationId: organizationId,
                RequestKey: "restart-inflight-1"),
        ]);
        runs.Transition(
            "run_restart_inflight",
            WorkflowRunStatuses.Running,
            null,
            "run.started",
            new { status = WorkflowRunStatuses.Running });
        runs.Transition(
            "run_restart_inflight",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });
        runs.Transition(
            "run_restart_inflight",
            WorkflowRunStatuses.Failed,
            "runtime failed",
            "run.failed",
            new { diagnostics = new[] { "runtime failed" }, invalidInput = false });

        // A pending request that was never dispatched before the restart.
        var pendingInput = new OutboxRunRequestInput(
            projectId,
            "example-story",
            "1.0.0",
            "{\"request\":{\"title\":\"Pending\",\"premise\":\"Recovered after restart.\"}}",
            null,
            null,
            null,
            "restart-pending-1",
            "human",
            actorId,
            "owner",
            actorId,
            null,
            null,
            ["read", "run"]);
        var pending = operations.CreateWorkItemRunRequest(
            organizationId,
            workItem.WorkItemId,
            pendingInput,
            Owner,
            now);
        Assert.NotNull(pending);

        // A linked run whose transitions committed while the host was down.
        runs.CreateRuns(
        [
            new WorkflowRunSeed(
                "run_restart_missed",
                package,
                "{}",
                null,
                null,
                projectId,
                null,
                null,
                null,
                OrganizationId: organizationId,
                RequestKey: "missed-run-key"),
        ]);
        Assert.NotNull(operations.CreateOperationLink(
            organizationId,
            operation.OperationId,
            "assigned_run",
            "run",
            "run_restart_missed",
            actorId,
            Owner,
            now));
        Assert.NotNull(operations.CreateWorkItemLink(
            organizationId,
            workItem.WorkItemId,
            "assigned_run",
            "run",
            "run_restart_missed",
            actorId,
            Owner,
            now));
        runs.Transition(
            "run_restart_missed",
            WorkflowRunStatuses.Running,
            null,
            "run.started",
            new { status = WorkflowRunStatuses.Running });
        runs.Transition(
            "run_restart_missed",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });
        runs.Transition(
            "run_restart_missed",
            WorkflowRunStatuses.Failed,
            "runtime failed",
            "run.failed",
            new { diagnostics = new[] { "runtime failed" }, invalidInput = false });

        // A fresh host instance must recover both outbox requests, keep one run
        // per request key, and catch up every missed run transition.
        await using var restarted = await StartNetworkAsync(data.Path, runtime);
        using var restartedOwner = Client(restarted);
        await LoginAsync(restartedOwner, "owner", "correct horse battery");
        var workItemRunsPath = $"/api/operations/work-items/{workItem.WorkItemId}/runs";
        var pendingResult = await WaitForRunStateAsync(
            restartedOwner,
            workItemRunsPath,
            "restart-pending-1",
            WorkflowRunStatuses.Succeeded);
        var inFlightResult = await WaitForRunStateAsync(
            restartedOwner,
            workItemRunsPath,
            "restart-inflight-1",
            WorkflowRunStatuses.Failed);
        Assert.Equal("run_restart_inflight", inFlightResult.RunId);
        Assert.Equal("dispatched", pendingResult.OutboxStatus);
        Assert.Equal("dispatched", inFlightResult.OutboxStatus);

        using (var linked = await restartedOwner.GetAsync(workItemRunsPath))
        {
            Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
            using var body = JsonDocument.Parse(await linked.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, items.Length);
            foreach (var item in items)
            {
                Assert.True(item.GetProperty("observed").GetBoolean());
            }

            var missed = Assert.Single(
                items,
                item => item.GetProperty("runId").GetString() == "run_restart_missed");
            Assert.Equal(
                WorkflowRunStatuses.Failed,
                missed.GetProperty("status").GetString());
        }

        using (var runsResponse = await restartedOwner.GetAsync(
                   $"/api/runs?projectId={projectId}"))
        {
            Assert.Equal(HttpStatusCode.OK, runsResponse.StatusCode);
            using var body = JsonDocument.Parse(await runsResponse.Content.ReadAsStringAsync());
            var all = body.RootElement.EnumerateArray().ToArray();
            Assert.Equal(3, all.Length);
            Assert.Single(
                all,
                run => run.GetProperty("requestKey").GetString() == "restart-pending-1");
            var reused = Assert.Single(
                all,
                run => run.GetProperty("requestKey").GetString() == "restart-inflight-1");
            Assert.Equal("run_restart_inflight", reused.GetProperty("runId").GetString());
            Assert.Single(
                all,
                run => run.GetProperty("requestKey").GetString() == "missed-run-key");
        }

        using (var timeline = await restartedOwner.GetAsync(
                   $"/api/operations/{operation.OperationId}/timeline?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            var entries = body.RootElement.GetProperty("items")
                .EnumerateArray()
                .Select(item => item.Clone())
                .ToArray();
            void AssertComplete(string runId, params string[] eventTypes)
            {
                var entities = new[]
                {
                    ("work_item", workItem.WorkItemId),
                    ("operation", operation.OperationId),
                };
                foreach (var eventType in eventTypes)
                {
                    foreach (var (entityType, entityId) in entities)
                    {
                        Assert.Single(
                            entries,
                            entry => entry.GetProperty("eventType").GetString() == eventType
                                && entry.GetProperty("entityType").GetString() == entityType
                                && entry.GetProperty("entityId").GetString() == entityId
                                && entry.GetProperty("metadata").GetProperty("targetId").GetString() == runId);
                    }
                }
            }

            AssertComplete(
                pendingResult.RunId!,
                "run.queued",
                "run.started",
                "run.succeeded");
            AssertComplete(
                "run_restart_inflight",
                "run.queued",
                "run.started",
                "run.waiting_for_approval",
                "run.failed");
            AssertComplete(
                "run_restart_missed",
                "run.queued",
                "run.started",
                "run.waiting_for_approval",
                "run.failed");
        }
    }

    [Fact]
    public async Task Network_work_item_run_outbox_dispatches_once_and_exposes_run_state()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        await using var server = await StartNetworkAsync(data.Path, runtime);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string orgA;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            orgA = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        var projectId = await CreateProjectAsync(owner, csrf, "Outbox project");
        string operationId;
        using (var import = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        using (var operation = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Outbox engagement",
                       fields = new { engagement_summary = "Intake", service_line = "advisory" },
                   },
                   csrf,
                   "op"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string workItemId;
        using (var workItem = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new { title = "Run the workflow", kind = "task", operationId },
                   csrf,
                   "work"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var projectLink = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/{operationId}/links",
                   new
                   {
                       relation = "project_context",
                       targetType = "project",
                       targetId = projectId,
                   },
                   csrf,
                   "op-project"))
        {
            Assert.Equal(HttpStatusCode.Created, projectLink.StatusCode);
        }

        using (var badConnections = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       connections = new { provider = 1 },
                       requestKey = "wi-run-bad",
                   },
                   csrf,
                   "bad-connections"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badConnections.StatusCode);
        }

        string outboxId;
        using (var request = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-1",
                   },
                   csrf,
                   "submit-1"))
        {
            var text = await request.Content.ReadAsStringAsync();
            Assert.True(request.StatusCode == HttpStatusCode.Accepted, text);
            using var body = JsonDocument.Parse(text);
            outboxId = body.RootElement.GetProperty("outboxId").GetString()!;
            Assert.Equal("pending", body.RootElement.GetProperty("status").GetString());
            Assert.Equal("wi-run-1", body.RootElement.GetProperty("requestKey").GetString());
            Assert.False(body.RootElement.GetProperty("reused").GetBoolean());
            Assert.Equal(workItemId, body.RootElement.GetProperty("workItemId").GetString());
            Assert.Equal(operationId, body.RootElement.GetProperty("operationId").GetString());
        }

        using (var replay = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-1",
                   },
                   csrf,
                   "submit-1"))
        {
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Contains("true", values);
            using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(outboxId, body.RootElement.GetProperty("outboxId").GetString());
        }

        using (var duplicate = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-1",
                   },
                   csrf,
                   "submit-2"))
        {
            Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
            using var body = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
            Assert.Equal(outboxId, body.RootElement.GetProperty("outboxId").GetString());
            Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
        }

        var successful = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "wi-run-1",
            WorkflowRunStatuses.Succeeded);
        Assert.Equal(outboxId, successful.OutboxId);
        Assert.Equal("dispatched", successful.OutboxStatus);
        Assert.Equal(1, successful.RequestCount);
        var runId = successful.RunId!;

        using (var runs = await owner.GetAsync($"/api/runs?projectId={projectId}"))
        {
            Assert.Equal(HttpStatusCode.OK, runs.StatusCode);
            using var body = JsonDocument.Parse(await runs.Content.ReadAsStringAsync());
            var matching = body.RootElement.EnumerateArray()
                .Where(item => item.GetProperty("requestKey").GetString() == "wi-run-1")
                .ToArray();
            var run = Assert.Single(matching);
            Assert.Equal(runId, run.GetProperty("runId").GetString());
        }

        using (var operationRuns = await owner.GetAsync(
                   $"/api/operations/{operationId}/runs"))
        {
            Assert.Equal(HttpStatusCode.OK, operationRuns.StatusCode);
            using var body = JsonDocument.Parse(await operationRuns.Content.ReadAsStringAsync());
            var linked = body.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("runId").GetString() == runId);
            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                linked.GetProperty("status").GetString());
            Assert.True(linked.GetProperty("observed").GetBoolean());
            Assert.Equal(
                1,
                body.RootElement.GetProperty("requests").GetArrayLength());
        }

        // Early lifecycle events observed before the dispatch link existed are
        // backfilled into the operation timeline when the link is recorded.
        using (var timeline = await owner.GetAsync(
                   $"/api/operations/{operationId}/timeline?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            var eventTypes = body.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("eventType").GetString())
                .ToArray();
            Assert.Contains("run.queued", eventTypes);
            Assert.Contains("run.succeeded", eventTypes);
        }

        var audit = await WaitForAuditEventAsync(owner, "operation.run.requested");
        Assert.Contains(
            audit,
            item => item.GetProperty("target").GetProperty("id").GetString() == outboxId);
        var dispatchedAudit = await WaitForAuditEventAsync(owner, "operation.run.dispatched");
        Assert.Contains(
            dispatchedAudit,
            item => item.GetProperty("target").GetProperty("id").GetString() == outboxId
                && item.GetProperty("metadata").GetProperty("runId").GetString() == runId);

        // A fake runtime failure ends the run as failed and stays visible on
        // the linked work item and operation.
        runtime.FailSteps = true;
        using (var failingRun = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-fail",
                   },
                   csrf,
                   "submit-fail"))
        {
            Assert.Equal(HttpStatusCode.Accepted, failingRun.StatusCode);
        }

        var failedRun = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "wi-run-fail",
            WorkflowRunStatuses.Failed);
        Assert.NotEqual(runId, failedRun.RunId);
        using (var operationRuns = await owner.GetAsync(
                   $"/api/operations/{operationId}/runs"))
        {
            using var body = JsonDocument.Parse(await operationRuns.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("runId").GetString() == failedRun.RunId
                    && item.GetProperty("status").GetString() == WorkflowRunStatuses.Failed);
        }

        // A missing workflow is refused visibly in the outbox.
        using (var missingWorkflow = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "missing-workflow",
                       version = "9.9.9",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-missing",
                   },
                   csrf,
                   "submit-missing"))
        {
            Assert.Equal(HttpStatusCode.Accepted, missingWorkflow.StatusCode);
        }

        var failedDispatch = await WaitForOutboxFailureAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "wi-run-missing");
        Assert.Contains("not found", failedDispatch.LastError, StringComparison.Ordinal);
        var failedAudit = await WaitForAuditEventAsync(owner, "outbox.dispatch.failed");
        Assert.Contains(
            failedAudit,
            item => item.GetProperty("target").GetProperty("id").GetString()
                == failedDispatch.OutboxId);

        // A viewer cannot request a run, but can read linked run state.
        using (var createViewer = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{orgA}/users",
                   new
                   {
                       displayName = "runviewer",
                       loginName = "runviewer",
                       password = "runviewer-pass-12345",
                       roles = new[] { "viewer" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
        }

        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "runviewer", "runviewer-pass-12345");
        using (var viewerRuns = await viewer.GetAsync(
                   $"/api/operations/work-items/{workItemId}/runs"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerRuns.StatusCode);
        }

        using (var viewerStart = await SendNetworkAsync(
                   viewer,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                   },
                   viewerCsrf,
                   "viewer-start"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerStart.StatusCode);
        }

        // A request recorded for a revoked or missing actor cannot escalate at
        // dispatch: the host re-checks the recorded actor and fails visibly.
        var operations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var directNow = DateTimeOffset.UtcNow;
        var revokedActor = new OperationsActor("human", "user_revoked");
        var directWorkItem = operations.CreateWorkItem(
            orgA,
            new WorkItemCreateInput(
                "task",
                "Revoked actor task",
                null,
                null,
                null,
                null,
                null,
                null,
                null),
            revokedActor,
            directNow).Current;
        var directOutbox = operations.CreateWorkItemRunRequest(
            orgA,
            directWorkItem.WorkItemId,
            new OutboxRunRequestInput(
                projectId,
                "example-story",
                "1.0.0",
                "{\"request\":{\"title\":\"Denied\",\"premise\":\"No privilege escalation.\"}}",
                null,
                null,
                null,
                "revoked-actor-run",
                "human",
                "user_revoked",
                "revoked",
                "user_revoked",
                null,
                null,
                []),
            revokedActor,
            directNow.AddSeconds(1));
        Assert.NotNull(directOutbox);
        var revokedFailure = await WaitForOutboxFailureAsync(
            owner,
            $"/api/operations/work-items/{directWorkItem.WorkItemId}/runs",
            "revoked-actor-run");
        Assert.NotNull(revokedFailure.LastError);
        using (var runs = await owner.GetAsync($"/api/runs?projectId={projectId}"))
        {
            using var body = JsonDocument.Parse(await runs.Content.ReadAsStringAsync());
            Assert.DoesNotContain(
                body.RootElement.EnumerateArray(),
                item => item.GetProperty("requestKey").GetString() == "revoked-actor-run");
        }

        // Another organization cannot see or request runs for org A items.
        string orgB;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Other run org" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var body = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var switchOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = orgB },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var crossRead = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemId}/runs"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossRead.StatusCode);
        }

        using (var crossRequest = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "cross-org-run",
                   },
                   csrf,
                   "cross-org"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossRequest.StatusCode);
        }
    }

    [Fact]
    public async Task Dispatcher_retries_transient_failure_with_recorded_actor_and_completes_once()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var (_, workItem) = CreateOperationAndWorkItem(store, "org_a", now);
        var created = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            Input("project_1", "example-story", "1.0.0", "retry-req"),
            Owner,
            now.AddSeconds(-1));
        Assert.NotNull(created);
        var starter = new SequenceHostRunStarter();
        var dispatcher = new OperationsOutboxDispatcher(
            store,
            starter,
            new NoopRunLinkReconciler(),
            leaseDuration: TimeSpan.FromSeconds(30),
            initialRetryDelay: TimeSpan.FromMilliseconds(100),
            maxAttempts: 3);

        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var retry = Assert.Single(store.ListWorkItemRunRequests(
            "org_a",
            workItem.WorkItemId));
        Assert.Equal(OperationsOutboxStatuses.Pending, retry.Status);
        Assert.Equal(1, retry.Attempts);
        Assert.Contains("unavailable", retry.LastError, StringComparison.Ordinal);

        await Task.Delay(250);
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var completed = Assert.Single(store.ListWorkItemRunRequests(
            "org_a",
            workItem.WorkItemId));
        Assert.Equal(OperationsOutboxStatuses.Dispatched, completed.Status);
        Assert.Equal("run_retry", completed.RunId);
        Assert.Null(completed.LastError);
        Assert.Equal(2, starter.Calls);
        Assert.NotNull(starter.LastActor);
        Assert.Equal("human", starter.LastActor!.ActorType);
        Assert.Equal("user_owner", starter.LastActor.UserId);
        Assert.Equal("retry-req", starter.LastCommand!.RequestKey);
        Assert.Single(
            store.ListWorkItemLinks("org_a", workItem.WorkItemId),
            link => link.TargetId == "run_retry");
        Assert.Single(
            store.ListWorkItemEvents("org_a", workItem.WorkItemId),
            item => item.EventType == "work_item.run_dispatched");
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
    }

    [Fact]
    public async Task Dispatcher_retries_failed_link_reconciliation_on_the_next_loop_tick()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var (_, workItem) = CreateOperationAndWorkItem(store, "org_a", now);
        var created = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            Input("project_1", "example-story", "1.0.0", "reconcile-retry"),
            Owner,
            now.AddSeconds(-1));
        Assert.NotNull(created);
        var starter = new SequenceHostRunStarter(failFirst: false);
        var reconciler = new FlakyRunLinkReconciler();
        var dispatcher = new OperationsOutboxDispatcher(
            store,
            starter,
            reconciler,
            leaseDuration: TimeSpan.FromSeconds(30),
            initialRetryDelay: TimeSpan.FromMilliseconds(100),
            maxAttempts: 3);

        using var stop = new CancellationTokenSource();
        var loop = dispatcher.RunLoopAsync(
            TimeSpan.FromMilliseconds(10),
            stop.Token);
        await reconciler.Recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await loop;

        Assert.Equal(1, starter.Calls);
        Assert.True(reconciler.LinkedRunCalls >= 1);
        Assert.True(reconciler.FullCalls >= 2);
        var completed = Assert.Single(store.ListWorkItemRunRequests(
            "org_a",
            workItem.WorkItemId));
        Assert.Equal(OperationsOutboxStatuses.Dispatched, completed.Status);
        Assert.Equal("run_retry", completed.RunId);
    }

    [Fact]
    public async Task Network_waiting_run_is_visible_on_linked_operations_and_stays_in_approval_inbox()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        await using var server = await StartNetworkAsync(data.Path, runtime);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var projectId = await CreateProjectAsync(owner, csrf, "Waiting run project");
        string workItemId;
        using (var workItem = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new { title = "Wait for approval", kind = "task" },
                   csrf,
                   "wait-work"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var request = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "short-drama-production",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           brief = new
                           {
                               title = "Episode brief",
                               premise = "A short drama premise.",
                           },
                           context = new { summary = "Story context" },
                       },
                       requestKey = "waiting-run-1",
                   },
                   csrf,
                   "wait-submit"))
        {
            var text = await request.Content.ReadAsStringAsync();
            Assert.True(request.StatusCode == HttpStatusCode.Accepted, text);
        }

        var waiting = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "waiting-run-1",
            WorkflowRunStatuses.WaitingForApproval);
        Assert.Equal("outline-approval", waiting.WaitingStepId);
        Assert.Equal("dispatched", waiting.OutboxStatus);
        using (var detail = await owner.GetAsync($"/api/runs/{waiting.RunId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var body = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                body.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                "outline-approval",
                body.RootElement.GetProperty("pendingStepId").GetString());
        }

        using (var approvals = await owner.GetAsync($"/api/projects/{projectId}/approvals"))
        {
            Assert.Equal(HttpStatusCode.OK, approvals.StatusCode);
            using var body = JsonDocument.Parse(await approvals.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.EnumerateArray(),
                item => item.GetProperty("runId").GetString() == waiting.RunId
                    && item.GetProperty("stepId").GetString() == "outline-approval");
        }

        using (var workItemRuns = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemId}/runs"))
        {
            using var body = JsonDocument.Parse(await workItemRuns.Content.ReadAsStringAsync());
            var linked = body.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("runId").GetString() == waiting.RunId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                linked.GetProperty("status").GetString());
            Assert.Equal("outline-approval", linked.GetProperty("waitingStepId").GetString());
            Assert.True(linked.GetProperty("observed").GetBoolean());
        }
    }

    [Fact]
    public void Work_item_readiness_requires_succeeded_linked_run_and_artifact_evidence()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var (operation, _) = CreateOperationAndWorkItem(store, "org_a", now);
        var team = store.CreateTeam(
            "org_a",
            "Evidence team",
            null,
            null,
            Owner,
            now.AddSeconds(3)).Current;
        var item = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "Evidence gated task",
                null,
                null,
                operation.OperationId,
                null,
                null,
                [WorkItemCompletionCriteriaKinds.LinkedRunSucceeded,
                    WorkItemCompletionCriteriaKinds.ArtifactEvidence],
                null),
            Owner,
            now.AddSeconds(4)).Current;
        var assigned = store.AssignWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemAssigneeTypes.Team,
            team.TeamId,
            null,
            null,
            Owner,
            now.AddSeconds(5))!.Current;
        var progress = store.TransitionWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemStates.InProgress,
            null,
            assigned.UpdatedAt,
            assigned.Version,
            Owner,
            now.AddSeconds(6))!.Current;

        var initial = store.GetWorkItemCompletionReadiness("org_a", item.WorkItemId)!;
        Assert.False(initial.Ready);
        Assert.Contains(initial.Blockers, value => value.Contains("successful run", StringComparison.Ordinal));
        Assert.Contains(initial.Blockers, value => value.Contains("artifact reference", StringComparison.Ordinal));

        var runLink = store.CreateWorkItemLink(
            "org_a",
            item.WorkItemId,
            "assigned_run",
            "run",
            "run_evidence",
            Owner.Id,
            Owner,
            now.AddSeconds(7))!;
        var artifactLink = store.CreateWorkItemLink(
            "org_a",
            item.WorkItemId,
            "evidence",
            "artifact",
            "statement-of-work:draft",
            Owner.Id,
            Owner,
            now.AddSeconds(8),
            1)!;
        Assert.Contains(
            store.ListWorkItemArtifactLinks("org_a", item.WorkItemId),
            link => link.LinkId == artifactLink.Link.LinkId);

        store.RecordRunObserved(
            "org_a",
            "run_evidence",
            1,
            "project_1",
            "run.waiting_for_approval",
            WorkflowRunStatuses.WaitingForApproval,
            "approval",
            now.AddSeconds(9),
            now.AddSeconds(9));
        var waiting = store.GetWorkItemCompletionReadiness("org_a", item.WorkItemId)!;
        Assert.False(waiting.Ready);
        Assert.Contains(waiting.Blockers, value => value.Contains("successful run", StringComparison.Ordinal));
        var waitingError = Assert.Throws<OperationsConflictException>(() => store.CompleteWorkItem(
            "org_a", item.WorkItemId, null, null, Owner, now.AddSeconds(10)));
        Assert.Contains("successful run", waitingError.Message, StringComparison.Ordinal);

        store.RecordRunObserved(
            "org_a",
            "run_evidence",
            2,
            "project_1",
            "run.failed",
            WorkflowRunStatuses.Failed,
            null,
            now.AddSeconds(11),
            now.AddSeconds(11));
        var failed = store.GetWorkItemCompletionReadiness("org_a", item.WorkItemId)!;
        Assert.False(failed.Ready);
        Assert.Throws<OperationsConflictException>(() => store.CompleteWorkItem(
            "org_a", item.WorkItemId, null, null, Owner, now.AddSeconds(12)));

        store.RecordRunObserved(
            "org_a",
            "run_evidence",
            3,
            "project_1",
            "run.succeeded",
            WorkflowRunStatuses.Succeeded,
            null,
            now.AddSeconds(13),
            now.AddSeconds(13));
        var ready = store.GetWorkItemCompletionReadiness("org_a", item.WorkItemId)!;
        Assert.True(ready.Ready);
        var completed = store.CompleteWorkItem(
            "org_a",
            item.WorkItemId,
            progress.UpdatedAt,
            progress.Version,
            Owner,
            now.AddSeconds(14))!.Current;
        Assert.Equal(WorkItemStates.Done, completed.Status);

        var timeline = store.ListWorkItemTimeline("org_a", item.WorkItemId);
        var completedEntry = timeline.Single(entry => entry.EventType == "work_item.completed");
        Assert.Contains("run_evidence", completedEntry.MetadataJson, StringComparison.Ordinal);
        Assert.Contains("statement-of-work:draft", completedEntry.MetadataJson, StringComparison.Ordinal);
        Assert.Contains(
            timeline,
            entry => entry.EventType == "operation.link.created"
                && entry.MetadataJson.Contains(runLink.Link.LinkId, StringComparison.Ordinal));
        Assert.Contains(timeline, entry => entry.EventType == "run.succeeded");
        Assert.Contains(timeline, entry => entry.EventType == "run.waiting_for_approval");
        Assert.Contains(timeline, entry => entry.EventType == "run.failed");
        Assert.False(store.GetWorkItemCompletionReadiness("org_b", item.WorkItemId) is not null);

        // Links on another work item of the same operation do not satisfy this
        // work item, but links on the owning operation itself do.
        var sibling = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "Sibling evidence task",
                null,
                null,
                operation.OperationId,
                null,
                null,
                [WorkItemCompletionCriteriaKinds.LinkedRunSucceeded,
                    WorkItemCompletionCriteriaKinds.ArtifactEvidence],
                null),
            Owner,
            now.AddSeconds(15)).Current;
        Assert.False(
            store.GetWorkItemCompletionReadiness("org_a", sibling.WorkItemId)!.Ready);
        Assert.Empty(store.ListWorkItemArtifactLinks("org_a", sibling.WorkItemId));
        var operationLinked = store.CreateOperationLink(
            "org_a",
            operation.OperationId,
            "assigned_run",
            "run",
            "run_evidence",
            Owner.Id,
            Owner,
            now.AddSeconds(16))!;
        Assert.NotNull(operationLinked);
        var operationArtifact = store.CreateOperationLink(
            "org_a",
            operation.OperationId,
            "evidence",
            "artifact",
            "statement-of-work:draft",
            Owner.Id,
            Owner,
            now.AddSeconds(17),
            1)!;
        Assert.NotNull(operationArtifact);
        var siblingReadiness = store.GetWorkItemCompletionReadiness("org_a", sibling.WorkItemId)!;
        Assert.True(siblingReadiness.Ready);
        Assert.Single(store.ListWorkItemArtifactLinks("org_a", sibling.WorkItemId));
    }

    [Fact]
    public async Task Network_professional_services_pilot_completes_with_linked_run_and_artifact_evidence()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        await using var server = await StartNetworkAsync(data.Path, runtime);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string ownerId;
        using (var me = await owner.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            using var body = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
            ownerId = body.RootElement.GetProperty("userId").GetString()!;
        }

        var projectId = await CreateProjectAsync(owner, csrf, "Pilot project");
        using (var import = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "pilot-import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string partyId;
        using (var party = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/parties",
                   new
                   {
                       displayName = "Acme Client",
                       kind = "organization",
                       contactReference = "client@example.test",
                   },
                   csrf,
                   "pilot-party"))
        {
            Assert.Equal(HttpStatusCode.Created, party.StatusCode);
            using var body = JsonDocument.Parse(await party.Content.ReadAsStringAsync());
            partyId = body.RootElement.GetProperty("partyId").GetString()!;
        }

        string operationId;
        using (var operation = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Acme engagement",
                       partyId,
                       fields = new
                       {
                           engagement_summary = "Advisory intake for Acme",
                           service_line = "advisory",
                       },
                   },
                   csrf,
                   "pilot-operation"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        async Task<string> CreateRecordAsync(
            string key,
            string recordTypeKey,
            object data,
            object[] relations)
        {
            using var response = await SendNetworkAsync(
                owner,
                HttpMethod.Post,
                $"/api/operations/{operationId}/records",
                new { recordTypeKey, data, relations },
                csrf,
                key);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, text);
            using var body = JsonDocument.Parse(text);
            return body.RootElement.GetProperty("recordId").GetString()!;
        }

        await CreateRecordAsync(
            "pilot-client-record",
            "client",
            new { legal_name = "Acme Client" },
            [new { relation = "primary_party", targetType = "party", targetId = partyId }]);
        var engagementRecordId = await CreateRecordAsync(
            "pilot-engagement-record",
            "engagement",
            new { engagement_name = "Acme engagement" },
            [new { relation = "client", targetType = "party", targetId = partyId }]);
        var intakeRecordId = await CreateRecordAsync(
            "pilot-intake-record",
            "engagement_intake",
            new
            {
                client_name = "Acme Client",
                urgency = "high",
                intake_summary = "Advisory scope confirmed during intake call.",
            },
            [
                new { relation = "client", targetType = "party", targetId = partyId },
                new
                {
                    relation = "engagement",
                    targetType = "record",
                    targetId = engagementRecordId,
                    targetTypeKey = "engagement",
                },
            ]);
        _ = intakeRecordId;
        await CreateRecordAsync(
            "pilot-sow-record",
            "statement_of_work",
            new
            {
                title = "Acme advisory statement of work",
                scope = "Advisory review and recommendations.",
                fee_amount = 25000,
                currency = "USD",
            },
            [
                new { relation = "client", targetType = "party", targetId = partyId },
                new
                {
                    relation = "engagement",
                    targetType = "record",
                    targetId = engagementRecordId,
                    targetTypeKey = "engagement",
                },
            ]);

        using (var team = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/teams",
                   new { name = "Consulting team", memberUserIds = new[] { ownerId } },
                   csrf,
                   "pilot-team"))
        {
            Assert.Equal(HttpStatusCode.Created, team.StatusCode);
        }

        string queueId;
        using (var queue = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/queues",
                   new { name = "Intake queue", memberUserIds = new[] { ownerId } },
                   csrf,
                   "pilot-queue"))
        {
            Assert.Equal(HttpStatusCode.Created, queue.StatusCode);
            using var body = JsonDocument.Parse(await queue.Content.ReadAsStringAsync());
            queueId = body.RootElement.GetProperty("queueId").GetString()!;
        }

        string workItemId;
        using (var workItem = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new
                   {
                       title = "Draft statement of work",
                       kind = "task",
                       operationId,
                       queueId,
                       completionCriteria = new[]
                       {
                           WorkItemCompletionCriteriaKinds.DecisionRecorded,
                           WorkItemCompletionCriteriaKinds.LinkedRunSucceeded,
                           WorkItemCompletionCriteriaKinds.ArtifactEvidence,
                       },
                   },
                   csrf,
                   "pilot-work-item"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
            Assert.False(body.RootElement.GetProperty("readyForCompletion").GetBoolean());
            Assert.Equal(3, body.RootElement.GetProperty("completionBlockers").GetArrayLength());
        }

        using (var assign = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/assign",
                   new { assigneeType = "person", assigneeId = ownerId },
                   csrf,
                   "pilot-assign"))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }

        using (var progress = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/transition",
                   new { status = WorkItemStates.InProgress },
                   csrf,
                   "pilot-progress"))
        {
            Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        }

        string decisionId;
        using (var requestDecision = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { prompt = "Approve statement-of-work intake?" },
                   csrf,
                   "pilot-decision-open"))
        {
            var text = await requestDecision.Content.ReadAsStringAsync();
            Assert.True(requestDecision.StatusCode == HttpStatusCode.Created, text);
            using var body = JsonDocument.Parse(text);
            decisionId = body.RootElement.GetProperty("decision").GetProperty("decisionId").GetString()!;
        }

        using (var recordDecision = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new
                   {
                       decisionId,
                       outcome = DecisionOutcomes.Approved,
                       note = "Intake scope approved.",
                   },
                   csrf,
                   "pilot-decision-record"))
        {
            var text = await recordDecision.Content.ReadAsStringAsync();
            Assert.True(recordDecision.StatusCode == HttpStatusCode.OK, text);
            using var body = JsonDocument.Parse(text);
            Assert.Equal(
                WorkItemStates.InProgress,
                body.RootElement.GetProperty("workItem").GetProperty("status").GetString());
        }

        var runInputs = new
        {
            intake = new
            {
                clientName = "Acme Client",
                engagementTitle = "Acme engagement",
                serviceLine = "advisory",
                requestedServices = new[] { "advisory" },
                urgency = "high",
                intakeSummary = "Advisory scope confirmed during intake call.",
                budgetAmount = 25000,
            },
        };
        using (var runRequest = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "statement-of-work",
                       version = "1.0.0",
                       projectId,
                       inputs = runInputs,
                       requestKey = "pilot-statement-of-work",
                   },
                   csrf,
                   "pilot-run"))
        {
            var text = await runRequest.Content.ReadAsStringAsync();
            Assert.True(runRequest.StatusCode == HttpStatusCode.Accepted, text);
        }

        using (var duplicateRun = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "statement-of-work",
                       version = "1.0.0",
                       projectId,
                       inputs = runInputs,
                       requestKey = "pilot-statement-of-work",
                   },
                   csrf,
                   "pilot-run-duplicate"))
        {
            Assert.Equal(HttpStatusCode.Accepted, duplicateRun.StatusCode);
            using var body = JsonDocument.Parse(await duplicateRun.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
        }

        var successful = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "pilot-statement-of-work",
            WorkflowRunStatuses.Succeeded);
        Assert.Equal(1, successful.RequestCount);
        var runId = successful.RunId!;

        var beforeEvidence = await GetJsonAsync(owner, $"/api/operations/work-items/{workItemId}");
        Assert.False(beforeEvidence.GetProperty("readyForCompletion").GetBoolean());
        Assert.Contains(
            beforeEvidence.GetProperty("completionBlockers").EnumerateArray()
                .Select(item => item.GetString()!),
            blocker => blocker.Contains("artifact reference", StringComparison.Ordinal));
        using (var refused = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/complete",
                   new { },
                   csrf,
                   "pilot-complete-too-early"))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains(
                "artifact reference",
                await refused.Content.ReadAsStringAsync(),
                StringComparison.OrdinalIgnoreCase);
        }

        string artifactId;
        int artifactVersion;
        using (var artifacts = await owner.GetAsync($"/api/projects/{projectId}/artifacts"))
        {
            Assert.Equal(HttpStatusCode.OK, artifacts.StatusCode);
            using var body = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
            var family = body.RootElement.GetProperty("families").EnumerateArray()
                .First(item => item.GetProperty("artifactId").GetString()!
                    .StartsWith("statement-of-work", StringComparison.Ordinal));
            artifactId = family.GetProperty("artifactId").GetString()!;
            artifactVersion = family.GetProperty("versions")[0].GetProperty("version").GetInt32();
        }

        using (var linkArtifact = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/links",
                   new
                   {
                       relation = "evidence",
                       targetType = "artifact",
                       targetId = artifactId,
                       targetVersion = artifactVersion,
                   },
                   csrf,
                   "pilot-artifact-link"))
        {
            var text = await linkArtifact.Content.ReadAsStringAsync();
            Assert.True(linkArtifact.StatusCode == HttpStatusCode.Created, text);
        }

        using (var evidence = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemId}/evidence"))
        {
            Assert.Equal(HttpStatusCode.OK, evidence.StatusCode);
            using var body = JsonDocument.Parse(await evidence.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("available", item.GetProperty("status").GetString());
            Assert.Equal(artifactId, item.GetProperty("artifactId").GetString());
            Assert.Equal(artifactVersion, item.GetProperty("version").GetInt32());
            Assert.Equal(projectId, item.GetProperty("projectId").GetString());
            Assert.Equal(runId, item.GetProperty("runId").GetString());
            Assert.Equal("draft", item.GetProperty("stepId").GetString());
            Assert.NotNull(item.GetProperty("contentUrl").GetString());
        }

        using (var operationEvidence = await owner.GetAsync(
                   $"/api/operations/{operationId}/evidence"))
        {
            Assert.Equal(HttpStatusCode.OK, operationEvidence.StatusCode);
            using var body = JsonDocument.Parse(await operationEvidence.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        var ready = await GetJsonAsync(owner, $"/api/operations/work-items/{workItemId}");
        Assert.True(ready.GetProperty("readyForCompletion").GetBoolean());
        using (var complete = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/complete",
                   new { },
                   csrf,
                   "pilot-complete"))
        {
            var text = await complete.Content.ReadAsStringAsync();
            Assert.True(complete.StatusCode == HttpStatusCode.OK, text);
            using var body = JsonDocument.Parse(text);
            Assert.Equal(
                WorkItemStates.Done,
                body.RootElement.GetProperty("status").GetString());
        }

        var timelineBody = await GetJsonAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/timeline");
        var timeline = timelineBody.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "decision.recorded");
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "run.succeeded");
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "operation.link.created"
            && entry.GetProperty("metadata").GetProperty("targetType").GetString() == "artifact");
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "work_item.completed"
            && entry.GetProperty("metadata").GetProperty("linkedRunIds").GetArrayLength() == 1);
        var runEntry = timeline.First(entry => entry.GetProperty("eventType").GetString() == "run.succeeded");
        Assert.Equal("pilot-statement-of-work", runEntry.GetProperty("correlationId").GetString());
        using (var operationTimeline = await owner.GetAsync(
                   $"/api/operations/{operationId}/timeline?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, operationTimeline.StatusCode);
            using var body = JsonDocument.Parse(await operationTimeline.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.GetProperty("items").EnumerateArray(),
                entry => entry.GetProperty("eventType").GetString() == "run.succeeded"
                    && entry.GetProperty("links").EnumerateArray().Any(link =>
                        link.GetProperty("type").GetString() == "run"
                        && link.GetProperty("id").GetString() == runId));
        }

        var audit = await WaitForAuditEventAsync(owner, "work_item.completed");
        Assert.Contains(
            audit,
            item => item.GetProperty("target").GetProperty("id").GetString() == workItemId
                && item.GetProperty("metadata").GetProperty("criteriaKinds")
                    .EnumerateArray().Any(value => value.GetString() == "artifact_evidence"));

        // Cross-organization artifact evidence never resolves or leaks project,
        // run or content metadata, and the API refuses the cross-org link.
        string orgA;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            orgA = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        string orgB;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Pilot other organization" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var body = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var switchOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = orgB },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var importB = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "pilot-import-b"))
        {
            Assert.Equal(HttpStatusCode.OK, importB.StatusCode);
        }

        string operationB;
        using (var createB = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Other organization engagement",
                       fields = new
                       {
                           engagement_summary = "Only B",
                           service_line = "advisory",
                       },
                   },
                   csrf,
                   "pilot-op-b"))
        {
            Assert.Equal(HttpStatusCode.Created, createB.StatusCode);
            using var body = JsonDocument.Parse(await createB.Content.ReadAsStringAsync());
            operationB = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string workItemB;
        using (var createWorkB = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new { title = "Other organization work", kind = "task", operationId = operationB },
                   csrf,
                   "pilot-work-b"))
        {
            Assert.Equal(HttpStatusCode.Created, createWorkB.StatusCode);
            using var body = JsonDocument.Parse(await createWorkB.Content.ReadAsStringAsync());
            workItemB = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var deniedLink = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemB}/links",
                   new
                   {
                       relation = "evidence",
                       targetType = "artifact",
                       targetId = artifactId,
                       targetVersion = artifactVersion,
                   },
                   csrf,
                   "pilot-cross-org-link"))
        {
            Assert.Equal(HttpStatusCode.NotFound, deniedLink.StatusCode);
        }

        var directOperations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        directOperations.CreateWorkItemLink(
            orgB,
            workItemB,
            "evidence",
            "artifact",
            artifactId,
            ownerId,
            new OperationsActor("human", ownerId),
            DateTimeOffset.UtcNow,
            artifactVersion);
        using (var hiddenEvidence = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemB}/evidence"))
        {
            Assert.Equal(HttpStatusCode.OK, hiddenEvidence.StatusCode);
            using var body = JsonDocument.Parse(await hiddenEvidence.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("unavailable", item.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("projectId").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("runId").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("contentUrl").ValueKind);
        }

        using (var hiddenInA = await owner.GetAsync("/api/operations/work-items"))
        {
            Assert.Equal(HttpStatusCode.OK, hiddenInA.StatusCode);
            using var body = JsonDocument.Parse(await hiddenInA.Content.ReadAsStringAsync());
            Assert.DoesNotContain(
                body.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("workItemId").GetString() == workItemId);
        }

        using (var switchBack = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = orgA },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        }

        using (var crossOrgRead = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemB}/evidence"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossOrgRead.StatusCode);
        }
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static OutboxRunRequestInput Input(
        string projectId,
        string workflowId,
        string version,
        string requestKey) =>
        new(
            projectId,
            workflowId,
            version,
            "{}",
            null,
            null,
            null,
            requestKey,
            "human",
            "user_owner",
            "owner",
            "user_owner",
            null,
            null,
            ["read", "run"]);

    private static (OperationRecord Operation, WorkItemRecord WorkItem)
        CreateOperationAndWorkItem(
            OperationsStore store,
            string organizationId,
            DateTimeOffset now)
    {
        var draft = new OperationTypeDefinitionDraft(
            "engagement",
            "Engagement",
            "Operation type",
            new OperationTypeDefinitionSchema(
                "open",
                ["open", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["open"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [],
                [],
                null,
                null,
                null));
        store.CreateOperationTypeDraft(organizationId, draft, now);
        store.PublishOperationType(organizationId, "engagement", 1, now.AddSeconds(1));
        var operation = store.CreateOperation(
            organizationId,
            "engagement",
            1,
            "Outbox operation",
            null,
            null,
            null,
            null,
            null,
            Owner,
            now.AddSeconds(2));
        var workItem = store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput(
                "task",
                "Outbox work item",
                null,
                null,
                operation.OperationId,
                null,
                null,
                null,
                null),
            Owner,
            now.AddSeconds(3)).Current;
        return (operation, workItem);
    }

    private static async Task<string> CreateProjectAsync(
        HttpClient client,
        string csrf,
        string name)
    {
        using var project = await SendNetworkAsync(
            client,
            HttpMethod.Post,
            "/api/projects",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, project.StatusCode);
        using var body = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<LinkedRunWaitResult> WaitForRunStateAsync(
        HttpClient client,
        string path,
        string requestKey,
        string status)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        string? lastBody = null;
        string? runDetail = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(path);
            lastBody = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var document = JsonDocument.Parse(lastBody);
                var root = document.RootElement;
                var requests = root.GetProperty("requests").EnumerateArray().ToArray();
                var request = requests.FirstOrDefault(item =>
                    item.GetProperty("requestKey").GetString() == requestKey);
                if (request.ValueKind == JsonValueKind.Object
                    && request.TryGetProperty("runId", out var runIdValue)
                    && runIdValue.ValueKind == JsonValueKind.String)
                {
                    var runId = runIdValue.GetString()!;
                    var linked = root.GetProperty("items").EnumerateArray()
                        .FirstOrDefault(item => item.GetProperty("runId").GetString() == runId);
                    if (linked.ValueKind == JsonValueKind.Object
                        && linked.GetProperty("status").GetString() == status)
                    {
                        return new LinkedRunWaitResult(
                            request.GetProperty("outboxId").GetString()!,
                            request.GetProperty("status").GetString()!,
                            runId,
                            linked.TryGetProperty("waitingStepId", out var waiting)
                                && waiting.ValueKind == JsonValueKind.String
                                    ? waiting.GetString()
                                    : null,
                            requests.Length);
                    }

                    if (linked.ValueKind == JsonValueKind.Object
                        && linked.GetProperty("status").GetString() == WorkflowRunStatuses.Failed)
                    {
                        using var detail = await client.GetAsync($"/api/runs/{runId}");
                        runDetail = await detail.Content.ReadAsStringAsync();
                        throw new Xunit.Sdk.XunitException(
                            $"Run {runId} failed before reaching '{status}'. Detail: {runDetail}");
                    }
                }
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException(
            $"Run for request '{requestKey}' did not reach '{status}'. Last body: {lastBody}");
    }

    private static async Task<OutboxFailureWaitResult> WaitForOutboxFailureAsync(
        HttpClient client,
        string path,
        string requestKey)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        string? lastBody = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(path);
            lastBody = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var document = JsonDocument.Parse(lastBody);
                var request = document.RootElement.GetProperty("requests")
                    .EnumerateArray()
                    .FirstOrDefault(item =>
                        item.GetProperty("requestKey").GetString() == requestKey);
                if (request.ValueKind == JsonValueKind.Object
                    && request.GetProperty("status").GetString()
                        == OperationsOutboxStatuses.Failed)
                {
                    return new OutboxFailureWaitResult(
                        request.GetProperty("outboxId").GetString()!,
                        request.GetProperty("lastError").GetString() ?? string.Empty);
                }
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException(
            $"Outbox request '{requestKey}' did not fail. Last body: {lastBody}");
    }

    private static async Task<JsonElement[]> WaitForAuditEventAsync(
        HttpClient client,
        string eventType)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(
                $"/api/audit/events?eventType={Uri.EscapeDataString(eventType)}&limit=100");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync());
                var items = document.RootElement.GetProperty("items")
                    .EnumerateArray()
                    .Select(item => item.Clone())
                    .ToArray();
                if (items.Length > 0)
                {
                    return items;
                }
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException(
            $"Audit event '{eventType}' was not recorded.");
    }

    private sealed class NoopRunLinkReconciler : IOperationsRunLinkReconciler
    {
        public RunReconciliationResult ReconcileLinkedRun(string organizationId, string runId) =>
            new(0, 0, 0);

        public RunReconciliationResult ReconcileLinkedRuns() => new(0, 0, 0);
    }

    private sealed class FlakyRunLinkReconciler : IOperationsRunLinkReconciler
    {
        private int _fullCalls;

        public int LinkedRunCalls { get; private set; }

        public int FullCalls => Volatile.Read(ref _fullCalls);

        public TaskCompletionSource Recovered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RunReconciliationResult ReconcileLinkedRun(string organizationId, string runId)
        {
            LinkedRunCalls++;
            throw new InvalidOperationException("transient reconciliation failure");
        }

        public RunReconciliationResult ReconcileLinkedRuns()
        {
            if (Interlocked.Increment(ref _fullCalls) == 1)
            {
                throw new InvalidOperationException("transient reconciliation failure");
            }

            Recovered.TrySetResult();
            return new RunReconciliationResult(0, 0, 0);
        }
    }

    private sealed class SequenceHostRunStarter(bool failFirst = true) : StoryForge.App.Web.Workflows.IHostRunStarter
    {
        public int Calls { get; private set; }

        public StoryForge.App.Web.Workflows.HostRunStartActor? LastActor { get; private set; }

        public StoryForge.App.Web.Workflows.HostRunStartCommand? LastCommand { get; private set; }

        public Task<StoryForge.App.Web.Workflows.HostRunStartOutcome> StartAsync(
            Microsoft.AspNetCore.Http.HttpContext context,
            StoryForge.App.Web.Workflows.HostRunStartCommand command,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StoryForge.App.Web.Workflows.HostRunStartOutcome> StartForActorAsync(
            StoryForge.App.Web.Workflows.HostRunStartActor actor,
            StoryForge.App.Web.Workflows.HostRunStartCommand command,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastActor = actor;
            LastCommand = command;
            if (failFirst && Calls == 1)
            {
                return Task.FromResult(
                    StoryForge.App.Web.Workflows.HostRunStartOutcome.Refused(
                        Results.StatusCode(StatusCodes.Status503ServiceUnavailable)));
            }

            return Task.FromResult(
                StoryForge.App.Web.Workflows.HostRunStartOutcome.Started(
                    new StoryForge.App.Web.Workflows.WorkflowRunStartResponseDto(
                        "run_retry",
                        WorkflowRunStatuses.Queued,
                        "retry-req",
                        false)));
        }
    }

    private sealed record LinkedRunWaitResult(
        string OutboxId,
        string OutboxStatus,
        string? RunId,
        string? WaitingStepId,
        int RequestCount);

    private sealed record OutboxFailureWaitResult(
        string OutboxId,
        string LastError);

    private sealed class FakeRuntimeHandler : HttpMessageHandler
    {
        public bool FailSteps { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath == "/v1/health")
            {
                return JsonResponse(HttpStatusCode.OK, RuntimeStubServer.HealthyHealth);
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri!.AbsolutePath == "/v1/workflow/steps/execute")
            {
                var body = request.Content is null
                    ? "{}"
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                if (FailSteps)
                {
                    return JsonResponse(
                        HttpStatusCode.OK,
                        """{"status":"failed","outputs":{},"diagnostics":["runtime step failed"]}""");
                }

                using var document = JsonDocument.Parse(body);
                var typeId = document.RootElement.TryGetProperty("type_id", out var value)
                    ? value.GetString()
                    : null;
                return typeId switch
                {
                    "plan.generate" => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "status": "succeeded",
                          "outputs": {
                            "plan": {
                              "title": "Episode",
                              "logline": "A short episode.",
                              "acts": [
                                {
                                  "id": "act-01",
                                  "summary": "The opening act.",
                                  "scenes": [
                                    {
                                      "id": "scene-01",
                                      "objective": "Establish the conflict.",
                                      "beats": ["The protagonist arrives."]
                                    }
                                  ]
                                }
                              ],
                              "continuity": ["The episode is one continuous night."]
                            }
                          },
                          "diagnostics": []
                        }
                        """),
                    "text.review" => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "status": "succeeded",
                          "outputs": { "result": { "score": 4, "notes": "ok" } },
                          "diagnostics": []
                        }
                        """),
                    _ => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "status": "succeeded",
                          "outputs": { "text": "draft text" },
                          "diagnostics": []
                        }
                        """),
                };
            }

            return JsonResponse(
                HttpStatusCode.NotFound,
                """{"error":{"code":"not_found","message":"No such route."}}""");
        }

        private static HttpResponseMessage JsonResponse(
            HttpStatusCode status,
            string body) =>
            new(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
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
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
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

    private static Task<WebServerHandle> StartNetworkAsync(
        string data,
        HttpMessageHandler runtime) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
            RuntimeHttpClient = new HttpClient(runtime, disposeHandler: false),
            ProviderTimeout = TimeSpan.FromSeconds(2),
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
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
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
                "storyforge-operations-outbox-" + Guid.NewGuid().ToString("N"));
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
