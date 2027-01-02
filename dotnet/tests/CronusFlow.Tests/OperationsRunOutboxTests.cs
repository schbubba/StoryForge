using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Operations;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Core.Workflows;
using CronusFlow.Operations;

namespace CronusFlow.Tests;

/// <summary>P2.2 outbox dispatch, run observation, reconciliation and visibility.</summary>
public sealed partial class OperationsRunOutboxTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");

    [Fact]
    public void Outbox_and_inbox_are_restart_safe_idempotent_and_reconcile_states()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        Assert.Equal(1, store.SchemaVersion);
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
        Assert.Equal(1, reopened.SchemaVersion);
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
    public void Backfill_after_early_run_observation_keeps_request_key_correlation()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var (operation, workItem) = CreateOperationAndWorkItem(store, "org_a", now);
        var created = store.CreateWorkItemRunRequest(
            "org_a",
            workItem.WorkItemId,
            Input("project_1", "example-story", "1.0.0", "req-early"),
            Owner,
            now);
        Assert.NotNull(created);
        var claimed = Assert.Single(store.ClaimDueOutboxRequests(
            "dispatcher_a",
            now.AddSeconds(30),
            now.AddSeconds(1)));

        var observed = store.RecordRunObserved(
            "org_a",
            "run_1",
            1,
            "project_1",
            "run.succeeded",
            WorkflowRunStatuses.Succeeded,
            null,
            now.AddSeconds(2),
            now.AddSeconds(2));
        Assert.True(observed.Created);
        Assert.DoesNotContain(
            store.ListTimeline("org_a", operation.OperationId),
            item => item.EventType == "run.succeeded");

        Assert.NotNull(store.CompleteOutboxDispatch(
            "org_a",
            claimed.OutboxId,
            "dispatcher_a",
            "run_1",
            now.AddSeconds(3)));

        var entry = Assert.Single(
            store.ListWorkItemTimeline("org_a", workItem.WorkItemId),
            item => item.EventType == "run.succeeded");
        using (var metadata = JsonDocument.Parse(entry.MetadataJson))
        {
            Assert.Equal(
                "req-early",
                metadata.RootElement.GetProperty("correlationId").GetString());
        }

        var businessEvent = Assert.Single(
            store.ListBusinessEvents("org_a", eventType: "run.succeeded"),
            item => item.SubjectId == "run_1");
        Assert.Equal("req-early", businessEvent.CorrelationId);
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
}
