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

public sealed partial class OperationsRunOutboxTests
{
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
            initialRetryDelay: TimeSpan.FromSeconds(1),
            maxAttempts: 3);

        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var retry = Assert.Single(store.ListWorkItemRunRequests(
            "org_a",
            workItem.WorkItemId));
        Assert.Equal(OperationsOutboxStatuses.Pending, retry.Status);
        Assert.Equal(1, retry.Attempts);
        Assert.Contains("unavailable", retry.LastError, StringComparison.Ordinal);

        await Task.Delay(1100);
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
}
