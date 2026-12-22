using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// P1.3 teams, queues, work items, assignment, dependencies and standalone
/// human decisions: domain, API, permissions, isolation and audit behavior.
/// </summary>
public sealed class OperationsWorkTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");
    private static readonly OperationsActor Manager = new("human", "user_manager");
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Teams_and_queues_manage_active_human_members_in_organization_scope()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));

        var team = store.CreateTeam(
            "org_a",
            "Support",
            "Customer support team",
            ["user_b", "user_a", "user_a"],
            Owner,
            BaseTime).Current;
        Assert.Equal(["user_a", "user_b"], team.MemberUserIds);
        Assert.Equal(DirectoryStates.Active, team.Status);
        Assert.NotNull(team.TeamId);
        Assert.Equal("team", team.TeamId[..4]);

        var queue = store.CreateQueue(
            "org_a",
            "Intake",
            null,
            ["user_a"],
            Owner,
            BaseTime.AddSeconds(1)).Current;
        Assert.Equal("queue", queue.QueueId[..5]);
        Assert.Equal(["user_a"], queue.MemberUserIds);

        Assert.Single(store.ListTeams("org_a", "active"));
        Assert.Single(store.ListQueues("org_a", "active"));
        Assert.Null(store.GetTeam("org_b", team.TeamId));
        Assert.Null(store.GetQueue("org_b", queue.QueueId));
        Assert.Empty(store.ListTeams("org_b"));
        Assert.Empty(store.ListQueues("org_b"));

        var updated = store.UpdateTeam(
            "org_a",
            team.TeamId,
            "Support desk",
            null,
            ["user_b"],
            membersSpecified: true,
            team.UpdatedAt,
            Manager,
            BaseTime.AddSeconds(2))!.Current;
        Assert.Equal("Support desk", updated.Name);
        Assert.Equal(["user_b"], updated.MemberUserIds);
        Assert.Throws<OperationsPreconditionFailedException>(() => store.UpdateTeam(
            "org_a",
            team.TeamId,
            "Stale",
            null,
            null,
            membersSpecified: false,
            team.UpdatedAt,
            Manager,
            BaseTime.AddSeconds(3)));

        var disabled = store.DisableTeam(
            "org_a",
            team.TeamId,
            updated.UpdatedAt,
            Manager,
            BaseTime.AddSeconds(4))!.Current;
        Assert.Equal(DirectoryStates.Disabled, disabled.Status);
        Assert.NotNull(disabled.DisabledAt);
        Assert.Throws<OperationsConflictException>(() => store.UpdateTeam(
            "org_a",
            team.TeamId,
            "Disabled edit",
            null,
            null,
            membersSpecified: false,
            disabled.UpdatedAt,
            Manager,
            BaseTime.AddSeconds(5)));

        // Team and queue changes are operational timeline entries only.
        Assert.Equal(3, CountTimelineRows(store, "org_a", "team", team.TeamId));
        Assert.Equal(1, CountTimelineRows(store, "org_a", "queue", queue.QueueId));
    }

    [Fact]
    public void Work_item_lifecycle_enforces_valid_transitions_and_completion()
    {
        Assert.False(WorkItemStates.CanTransition(WorkItemStates.Open, WorkItemStates.InProgress));
        Assert.True(WorkItemStates.CanTransition(WorkItemStates.Assigned, WorkItemStates.InProgress));
        Assert.True(WorkItemStates.CanTransition(WorkItemStates.WaitingForDecision, WorkItemStates.Open));

        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var queue = store.CreateQueue("org_a", "Queue", null, null, Owner, BaseTime).Current;
        var created = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "Prepare quote",
                null,
                "high",
                null,
                queue.QueueId,
                BaseTime.AddDays(1),
                ["manual_confirmation"],
                null),
            Owner,
            BaseTime).Current;
        Assert.Equal(WorkItemStates.Open, created.Status);
        Assert.Equal(1, created.Version);

        Assert.Throws<OperationsConflictException>(() => store.TransitionWorkItem(
            "org_a", created.WorkItemId, WorkItemStates.InProgress, null, null, null, Owner, BaseTime.AddSeconds(1)));
        Assert.Throws<OperationsValidationException>(() => store.TransitionWorkItem(
            "org_a", created.WorkItemId, WorkItemStates.Done, null, null, null, Owner, BaseTime.AddSeconds(1)));

        var assigned = store.AssignWorkItem(
            "org_a",
            created.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_a",
            null,
            null,
            Manager,
            BaseTime.AddSeconds(2))!.Current;
        Assert.Equal(WorkItemStates.Assigned, assigned.Status);
        Assert.Equal(2, assigned.Version);

        Assert.Throws<OperationsConflictException>(() => store.AssignWorkItem(
            "org_a",
            created.WorkItemId,
            WorkItemAssigneeTypes.Team,
            "team_x",
            null,
            null,
            Manager,
            BaseTime.AddSeconds(3)));

        var inProgress = store.TransitionWorkItem(
            "org_a",
            created.WorkItemId,
            WorkItemStates.InProgress,
            null,
            assigned.UpdatedAt,
            assigned.Version,
            Owner,
            BaseTime.AddSeconds(4))!.Current;
        Assert.Equal(WorkItemStates.InProgress, inProgress.Status);
        Assert.Throws<OperationsPreconditionFailedException>(() => store.CompleteWorkItem(
            "org_a",
            created.WorkItemId,
            inProgress.UpdatedAt,
            inProgress.Version - 1,
            Owner,
            BaseTime.AddSeconds(5)));
        var completed = store.CompleteWorkItem(
            "org_a",
            created.WorkItemId,
            inProgress.UpdatedAt,
            inProgress.Version,
            Owner,
            BaseTime.AddSeconds(6))!.Current;
        Assert.Equal(WorkItemStates.Done, completed.Status);
        Assert.NotNull(completed.CompletedAt);
        Assert.Throws<OperationsConflictException>(() => store.CancelWorkItem(
            "org_a", created.WorkItemId, "changed_mind", null, null, Owner, BaseTime.AddSeconds(7)));
        Assert.Throws<OperationsConflictException>(() => store.UpdateWorkItem(
            "org_a",
            created.WorkItemId,
            new WorkItemUpdateInput(null, "Changed", null, null, null, false, null, false, null, null, false),
            null,
            null,
            Owner,
            BaseTime.AddSeconds(8)));

        var cancelledItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Cancel me", null, null, null, null, null, null, null),
            Owner,
            BaseTime.AddSeconds(9)).Current;
        Assert.Throws<OperationsValidationException>(() => store.CancelWorkItem(
            "org_a", cancelledItem.WorkItemId, null, null, null, Owner, BaseTime.AddSeconds(10)));
        var cancelled = store.CancelWorkItem(
            "org_a",
            cancelledItem.WorkItemId,
            "not_needed",
            cancelledItem.UpdatedAt,
            cancelledItem.Version,
            Owner,
            BaseTime.AddSeconds(11))!.Current;
        Assert.Equal(WorkItemStates.Cancelled, cancelled.Status);
        Assert.Equal("not_needed", cancelled.CancellationReasonCode);
        Assert.NotNull(cancelled.CancelledAt);
        Assert.Throws<OperationsConflictException>(() => store.CompleteWorkItem(
            "org_a", cancelledItem.WorkItemId, null, null, Owner, BaseTime.AddSeconds(12)));
    }

    [Fact]
    public void Work_item_filters_cover_queue_assignee_due_status_and_operation()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var queue = store.CreateQueue("org_a", "Queue", null, null, Owner, BaseTime).Current;
        var otherQueue = store.CreateQueue("org_a", "Other", null, null, Owner, BaseTime).Current;
        var operation = CreateOperation(store, "org_a", "Engagement");
        var early = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Early", null, null, operation, queue.QueueId, BaseTime.AddHours(1), null, null),
            Owner,
            BaseTime.AddSeconds(1)).Current;
        var late = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Late", null, null, null, otherQueue.QueueId, BaseTime.AddDays(5), null, null),
            Owner,
            BaseTime.AddSeconds(2)).Current;
        var team = store.CreateTeam("org_a", "Team", null, null, Owner, BaseTime.AddSeconds(3)).Current;
        var assigned = store.AssignWorkItem(
            "org_a",
            early.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_a",
            null,
            null,
            Manager,
            BaseTime.AddSeconds(3))!.Current;
        store.ReassignWorkItem(
            "org_a",
            early.WorkItemId,
            WorkItemAssigneeTypes.Team,
            team.TeamId,
            null,
            null,
            Manager,
            BaseTime.AddSeconds(4));

        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(QueueId: queue.QueueId)));
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(QueueId: otherQueue.QueueId)));
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(
            AssigneeType: WorkItemAssigneeTypes.Team,
            AssigneeId: team.TeamId)));
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(Status: WorkItemStates.Assigned)));
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(OperationId: operation)));
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(
            DueBefore: BaseTime.AddDays(2))));
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(
            DueAfter: BaseTime.AddDays(2))));
        Assert.Equal(2, store.ListWorkItems("org_a").Count);
        Assert.Empty(store.ListWorkItems("org_b"));
        Assert.Equal(late.WorkItemId, store.GetWorkItem("org_a", late.WorkItemId)!.WorkItemId);
    }

    [Fact]
    public void Dependencies_reject_self_and_cycles_and_block_completion_until_done()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var a = CreateWorkItem(store, "org_a", "A", BaseTime);
        var b = CreateWorkItem(store, "org_a", "B", BaseTime.AddSeconds(1));
        var c = CreateWorkItem(store, "org_a", "C", BaseTime.AddSeconds(2));

        Assert.Throws<OperationsValidationException>(() => store.AddWorkItemDependency(
            "org_a", a.WorkItemId, a.WorkItemId, null, null, Owner, BaseTime.AddSeconds(3)));
        var bDependsA = store.AddWorkItemDependency(
            "org_a", b.WorkItemId, a.WorkItemId, null, null, Owner, BaseTime.AddSeconds(4))!.Current;
        var cDependsB = store.AddWorkItemDependency(
            "org_a", c.WorkItemId, b.WorkItemId, null, null, Owner, BaseTime.AddSeconds(5))!.Current;
        Assert.Equal([a.WorkItemId], store.ListWorkItemDependencies("org_a", b.WorkItemId)
            .Select(item => item.DependsOnWorkItemId).ToArray());
        Assert.Throws<OperationsConflictException>(() => store.AddWorkItemDependency(
            "org_a", a.WorkItemId, c.WorkItemId, null, null, Owner, BaseTime.AddSeconds(6)));
        Assert.Throws<OperationsConflictException>(() => store.UpdateWorkItem(
            "org_a",
            a.WorkItemId,
            new WorkItemUpdateInput(null, null, null, null, null, false, null, false, null, [c.WorkItemId], true),
            null,
            null,
            Owner,
            BaseTime.AddSeconds(6)));

        // Open -> blocked requires a reason or a dependency.
        var standalone = CreateWorkItem(store, "org_a", "Standalone", BaseTime.AddSeconds(6));
        Assert.Throws<OperationsValidationException>(() => store.TransitionWorkItem(
            "org_a", standalone.WorkItemId, WorkItemStates.Blocked, null, null, null, Owner, BaseTime.AddSeconds(7)));
        var blocked = store.TransitionWorkItem(
            "org_a",
            b.WorkItemId,
            WorkItemStates.Blocked,
            "waiting_on_prerequisite",
            bDependsA.UpdatedAt,
            bDependsA.Version,
            Owner,
            BaseTime.AddSeconds(8))!.Current;
        Assert.Equal(WorkItemStates.Blocked, blocked.Status);
        Assert.Throws<OperationsConflictException>(() => store.TransitionWorkItem(
            "org_a", b.WorkItemId, WorkItemStates.InProgress, null, null, null, Owner, BaseTime.AddSeconds(9)));

        // Start prerequisite A, assign and complete it.
        var aAssigned = store.AssignWorkItem(
            "org_a", a.WorkItemId, WorkItemAssigneeTypes.Person, "user_a", null, null, Manager, BaseTime.AddSeconds(10))!.Current;
        var aProgress = store.TransitionWorkItem(
            "org_a", a.WorkItemId, WorkItemStates.InProgress, null, aAssigned.UpdatedAt, aAssigned.Version, Owner, BaseTime.AddSeconds(11))!.Current;
        store.CompleteWorkItem(
            "org_a", a.WorkItemId, aProgress.UpdatedAt, aProgress.Version, Owner, BaseTime.AddSeconds(12));

        var unblocked = store.TransitionWorkItem(
            "org_a", b.WorkItemId, WorkItemStates.InProgress, null, blocked.UpdatedAt, blocked.Version, Owner, BaseTime.AddSeconds(13))!.Current;
        Assert.Equal(WorkItemStates.InProgress, unblocked.Status);
        var removed = store.RemoveWorkItemDependency(
            "org_a", c.WorkItemId, b.WorkItemId, cDependsB.UpdatedAt, cDependsB.Version, Owner, BaseTime.AddSeconds(14));
        Assert.True(removed!.Changed);

        // Terminal work items cannot have dependency links changed.
        var d = CreateWorkItem(store, "org_a", "D", BaseTime.AddSeconds(15));
        var dDependsA = store.AddWorkItemDependency(
            "org_a", d.WorkItemId, a.WorkItemId, null, null, Owner, BaseTime.AddSeconds(16))!.Current;
        store.CancelWorkItem(
            "org_a",
            d.WorkItemId,
            "no_longer_needed",
            dDependsA.UpdatedAt,
            dDependsA.Version,
            Owner,
            BaseTime.AddSeconds(17));
        Assert.Throws<OperationsConflictException>(() => store.RemoveWorkItemDependency(
            "org_a", d.WorkItemId, a.WorkItemId, null, null, Owner, BaseTime.AddSeconds(18)));
    }

    [Fact]
    public async Task Assignment_conflicts_are_atomic_and_reassignment_keeps_state()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var team = store.CreateTeam("org_a", "Desk", null, null, Owner, BaseTime).Current;
        var item = CreateWorkItem(store, "org_a", "Claim me", BaseTime.AddSeconds(1));
        var first = store.AssignWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_a",
            item.UpdatedAt,
            item.Version,
            Manager,
            BaseTime.AddSeconds(2))!.Current;

        Assert.Throws<OperationsPreconditionFailedException>(() => store.AssignWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_b",
            item.UpdatedAt,
            item.Version,
            Manager,
            BaseTime.AddSeconds(3)));
        Assert.Throws<OperationsConflictException>(() => store.AssignWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemAssigneeTypes.Team,
            team.TeamId,
            null,
            null,
            Manager,
            BaseTime.AddSeconds(4)));

        var progress = store.TransitionWorkItem(
            "org_a", item.WorkItemId, WorkItemStates.InProgress, null, first.UpdatedAt, first.Version, Owner, BaseTime.AddSeconds(5))!.Current;
        var reassigned = store.ReassignWorkItem(
            "org_a",
            item.WorkItemId,
            WorkItemAssigneeTypes.Team,
            team.TeamId,
            progress.UpdatedAt,
            progress.Version,
            Manager,
            BaseTime.AddSeconds(6))!.Current;
        Assert.Equal(WorkItemStates.InProgress, reassigned.Status);
        Assert.Equal(WorkItemAssigneeTypes.Team, reassigned.AssigneeType);
        Assert.Equal(team.TeamId, reassigned.AssigneeId);

        // Concurrent assignment attempts on one expected version produce one winner.
        var contended = CreateWorkItem(store, "org_a", "Race", BaseTime.AddSeconds(7));
        var results = new List<Exception?>();
        using var start = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 2).Select(index => Task.Run(() =>
        {
            start.Wait();
            try
            {
                store.AssignWorkItem(
                    "org_a",
                    contended.WorkItemId,
                    WorkItemAssigneeTypes.Person,
                    index == 0 ? "user_a" : "user_b",
                    contended.UpdatedAt,
                    contended.Version,
                    Manager,
                    BaseTime.AddSeconds(8 + index));
            }
            catch (Exception exception)
            {
                lock (results)
                {
                    results.Add(exception);
                }
            }
        })).ToArray();
        start.Set();
        await Task.WhenAll(tasks);
        Assert.Contains(results, exception => exception is OperationsPreconditionFailedException);
        Assert.Single(store.ListWorkItems("org_a", new WorkItemFilter(AssigneeType: "person", AssigneeId: "user_a"))
            .Concat(store.ListWorkItems("org_a", new WorkItemFilter(AssigneeType: "person", AssigneeId: "user_b"))));
    }

    [Fact]
    public void Standalone_decisions_are_human_only_recorded_once_and_move_work_state()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var item = CreateWorkItem(store, "org_a", "Approve refund", BaseTime.AddSeconds(1));

        Assert.Throws<OperationsValidationException>(() => store.CreateWorkItemDecision(
            "org_a",
            item.WorkItemId,
            "Approve?",
            null,
            null,
            null,
            null,
            null,
            new OperationsActor("service", "svc_1"),
            BaseTime.AddSeconds(2)));
        Assert.Throws<OperationsValidationException>(() => store.RecordWorkItemDecision(
            "org_a",
            item.WorkItemId,
            null,
            DecisionOutcomes.Approved,
            null,
            null,
            null,
            new OperationsActor("service", "svc_1"),
            BaseTime.AddSeconds(2)));

        var requested = store.CreateWorkItemDecision(
            "org_a",
            item.WorkItemId,
            "Approve the refund?",
            BaseTime.AddDays(1),
            null,
            null,
            item.UpdatedAt,
            item.Version,
            Owner,
            BaseTime.AddSeconds(3))!;
        Assert.Equal(DecisionStatuses.Open, requested.Decision.Status);
        Assert.Equal(WorkItemStates.WaitingForDecision, requested.CurrentWorkItem.Status);
        Assert.Null(requested.Decision.Outcome);
        Assert.Throws<OperationsConflictException>(() => store.CreateWorkItemDecision(
            "org_a",
            item.WorkItemId,
            "Second open?",
            null,
            null,
            null,
            null,
            null,
            Owner,
            BaseTime.AddSeconds(4)));

        var recorded = store.RecordWorkItemDecision(
            "org_a",
            item.WorkItemId,
            requested.Decision.DecisionId,
            DecisionOutcomes.Approved,
            "Looks good",
            requested.CurrentWorkItem.UpdatedAt,
            requested.CurrentWorkItem.Version,
            Manager,
            BaseTime.AddSeconds(5))!;
        Assert.Equal(DecisionStatuses.Recorded, recorded.Decision.Status);
        Assert.Equal(DecisionOutcomes.Approved, recorded.Decision.Outcome);
        Assert.Equal("user_manager", recorded.Decision.DeciderUserId);
        Assert.Equal(WorkItemStates.Open, recorded.CurrentWorkItem.Status);
        Assert.Null(recorded.CurrentWorkItem.AssigneeType);
        Assert.Equal(requested.Decision.DecisionId, recorded.PreviousDecision!.DecisionId);
        Assert.Throws<OperationsConflictException>(() => store.TransitionWorkItem(
            "org_a", item.WorkItemId, WorkItemStates.InProgress, null, null, null, Owner, BaseTime.AddSeconds(5)));

        // Approval still returns an assigned item to in_progress.
        var assignedForDecision = CreateWorkItem(store, "org_a", "Assigned approval", BaseTime.AddSeconds(5));
        var assigned = store.AssignWorkItem(
            "org_a",
            assignedForDecision.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_a",
            null,
            null,
            Manager,
            BaseTime.AddSeconds(5))!.Current;
        var assignedRequest = store.CreateWorkItemDecision(
            "org_a",
            assignedForDecision.WorkItemId,
            "Approve assigned?",
            null,
            null,
            null,
            assigned.UpdatedAt,
            assigned.Version,
            Owner,
            BaseTime.AddSeconds(6))!;
        var assignedApproved = store.RecordWorkItemDecision(
            "org_a",
            assignedForDecision.WorkItemId,
            assignedRequest.Decision.DecisionId,
            DecisionOutcomes.Approved,
            null,
            assignedRequest.CurrentWorkItem.UpdatedAt,
            assignedRequest.CurrentWorkItem.Version,
            Manager,
            BaseTime.AddSeconds(7))!.CurrentWorkItem;
        Assert.Equal(WorkItemStates.InProgress, assignedApproved.Status);

        // Combined create+record also respects assignment: unassigned stays open, assigned starts progress.
        var unassignedCombined = CreateWorkItem(store, "org_a", "Combined unassigned", BaseTime.AddSeconds(8));
        var combinedOpen = store.CreateWorkItemDecision(
            "org_a",
            unassignedCombined.WorkItemId,
            "Approve combined?",
            null,
            DecisionOutcomes.ChangeRequested,
            "Add detail",
            null,
            null,
            Owner,
            BaseTime.AddSeconds(9))!;
        Assert.Equal(DecisionStatuses.Recorded, combinedOpen.Decision.Status);
        Assert.Equal(WorkItemStates.Open, combinedOpen.CurrentWorkItem.Status);

        var assignedCombined = CreateWorkItem(store, "org_a", "Combined assigned", BaseTime.AddSeconds(10));
        store.AssignWorkItem(
            "org_a",
            assignedCombined.WorkItemId,
            WorkItemAssigneeTypes.Person,
            "user_a",
            null,
            null,
            Manager,
            BaseTime.AddSeconds(11));
        var combinedAssigned = store.CreateWorkItemDecision(
            "org_a",
            assignedCombined.WorkItemId,
            "Approve combined assigned?",
            null,
            DecisionOutcomes.Approved,
            null,
            null,
            null,
            Owner,
            BaseTime.AddSeconds(12))!;
        Assert.Equal(WorkItemStates.InProgress, combinedAssigned.CurrentWorkItem.Status);

        // Recorded decision is immutable and cannot be recorded twice.
        Assert.Throws<OperationsConflictException>(() => store.RecordWorkItemDecision(
            "org_a",
            item.WorkItemId,
            recorded.Decision.DecisionId,
            DecisionOutcomes.Rejected,
            null,
            null,
            null,
            Owner,
            BaseTime.AddSeconds(6)));
        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var tamper = connection.CreateCommand();
            tamper.CommandText = """
                UPDATE work_item_decisions SET outcome = 'rejected'
                WHERE organization_id = 'org_a' AND decision_id = $id;
                """;
            tamper.Parameters.AddWithValue("$id", recorded.Decision.DecisionId);
            Assert.Throws<SqliteException>(() => tamper.ExecuteNonQuery());
        }

        // A rejected decision cancels a waiting item.
        var item2 = CreateWorkItem(store, "org_a", "Reject me", BaseTime.AddSeconds(7));
        var requested2 = store.CreateWorkItemDecision(
            "org_a", item2.WorkItemId, "Approve?", null, null, null, null, null, Owner, BaseTime.AddSeconds(8))!;
        var rejected = store.RecordWorkItemDecision(
            "org_a",
            item2.WorkItemId,
            null,
            DecisionOutcomes.Rejected,
            null,
            requested2.CurrentWorkItem.UpdatedAt,
            requested2.CurrentWorkItem.Version,
            Owner,
            BaseTime.AddSeconds(9))!;
        Assert.Equal(WorkItemStates.Cancelled, rejected.CurrentWorkItem.Status);
        Assert.Equal("decision_rejected", rejected.CurrentWorkItem.CancellationReasonCode);
        Assert.Equal(WorkItemStates.WaitingForDecision, rejected.PreviousWorkItem.Status);
    }

    [Fact]
    public void Decision_completion_criterion_requires_an_approved_recorded_decision()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var operation = CreateOperation(store, "org_a", "Engagement");
        var item = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Needs approval", null, null, operation, null, null, ["decision_recorded"], null),
            Owner,
            BaseTime.AddSeconds(1)).Current;
        var assigned = store.AssignWorkItem(
            "org_a", item.WorkItemId, WorkItemAssigneeTypes.Person, "user_a", null, null, Manager, BaseTime.AddSeconds(2))!.Current;
        var progress = store.TransitionWorkItem(
            "org_a", item.WorkItemId, WorkItemStates.InProgress, null, assigned.UpdatedAt, assigned.Version, Owner, BaseTime.AddSeconds(3))!.Current;
        Assert.Throws<OperationsConflictException>(() => store.CompleteWorkItem(
            "org_a", item.WorkItemId, null, null, Owner, BaseTime.AddSeconds(4)));

        var requested = store.CreateWorkItemDecision(
            "org_a",
            item.WorkItemId,
            "Approve completion?",
            null,
            null,
            null,
            progress.UpdatedAt,
            progress.Version,
            Owner,
            BaseTime.AddSeconds(5))!;
        var approved = store.RecordWorkItemDecision(
            "org_a",
            item.WorkItemId,
            requested.Decision.DecisionId,
            DecisionOutcomes.Approved,
            null,
            requested.CurrentWorkItem.UpdatedAt,
            requested.CurrentWorkItem.Version,
            Owner,
            BaseTime.AddSeconds(6))!.CurrentWorkItem;
        var completed = store.CompleteWorkItem(
            "org_a",
            item.WorkItemId,
            approved.UpdatedAt,
            approved.Version,
            Owner,
            BaseTime.AddSeconds(7))!.Current;
        Assert.Equal(WorkItemStates.Done, completed.Status);
        Assert.Contains(
            store.ListWorkItemEvents("org_a", item.WorkItemId),
            itemEvent => itemEvent.EventType == "work_item.completed");
    }

    [Fact]
    public void Audit_contract_accepts_work_item_and_decision_metadata_without_free_text()
    {
        var events = new[]
        {
            new OperationsAuditEvent(
                OperationsAuditEvents.WorkItemCreated,
                "org_a",
                "create",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1", ["kind"] = "task", ["state"] = "open",
                    ["operationId"] = "op_1", ["queueId"] = "queue_1",
                }),
            new OperationsAuditEvent(
                OperationsAuditEvents.WorkItemAssigned,
                "org_a",
                "assign",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1", ["assigneeType"] = "team",
                    ["assigneeId"] = "team_1", ["priorState"] = "open", ["newState"] = "assigned",
                }),
            new OperationsAuditEvent(
                OperationsAuditEvents.WorkItemReassigned,
                "org_a",
                "reassign",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1", ["assigneeType"] = "person",
                    ["assigneeId"] = "user_1", ["state"] = "assigned",
                    ["priorAssigneeType"] = "team", ["priorAssigneeId"] = "team_1",
                }),
            new OperationsAuditEvent(
                OperationsAuditEvents.WorkItemCompleted,
                "org_a",
                "complete",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1", ["criteriaKinds"] = new[] { "manual_confirmation" },
                    ["state"] = "done",
                }),
            new OperationsAuditEvent(
                OperationsAuditEvents.WorkItemCancelled,
                "org_a",
                "cancel",
                "work_item",
                "wi_1",
                new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1", ["priorState"] = "open", ["reasonCode"] = "duplicate",
                }),
            new OperationsAuditEvent(
                OperationsAuditEvents.DecisionRecorded,
                "org_a",
                "record",
                "decision",
                "dec_1",
                new Dictionary<string, object?>
                {
                    ["decisionId"] = "dec_1", ["workItemId"] = "wi_1",
                    ["outcome"] = "approved", ["deciderUserId"] = "user_1",
                }),
        };
        foreach (var auditEvent in events)
        {
            var metadata = OperationsAuditContract.Validate(auditEvent);
            Assert.Equal("org_a", metadata.GetProperty("organizationId").GetString());
            if (auditEvent.EventType == OperationsAuditEvents.DecisionRecorded)
            {
                OperationsAuditContract.ValidateActor(auditEvent, "human", "user_1", metadata);
                Assert.Throws<OperationsAuditValidationException>(() =>
                    OperationsAuditContract.ValidateActor(auditEvent, "service", "user_1", metadata));
            }
        }

        Assert.Throws<OperationsAuditValidationException>(() =>
            OperationsAuditContract.Validate(events[0] with
            {
                Metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = "wi_1", ["kind"] = "task", ["state"] = "open",
                    ["title"] = "Free text title",
                },
            }));
        Assert.Throws<OperationsAuditValidationException>(() =>
            OperationsAuditContract.Validate(events[5] with
            {
                Metadata = new Dictionary<string, object?>
                {
                    ["decisionId"] = "dec_1", ["workItemId"] = "wi_1",
                    ["outcome"] = "approved", ["deciderUserId"] = "user_1",
                    ["prompt"] = "Approve this?",
                },
            }));
    }

    [Fact]
    public async Task Host_work_item_api_supports_teams_queues_assignment_decisions_and_audit()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        string teamId;
        using (var team = await SendAsync(client, HttpMethod.Post, "/api/operations/teams",
                   new { name = "Support", description = "Support team", memberUserIds = Array.Empty<string>() },
                   idempotencyKey: "team-1"))
        {
            Assert.Equal(HttpStatusCode.Created, team.StatusCode);
            using var body = JsonDocument.Parse(await team.Content.ReadAsStringAsync());
            teamId = body.RootElement.GetProperty("teamId").GetString()!;
            Assert.Equal("Support", body.RootElement.GetProperty("name").GetString());
        }

        using (var teamReplay = await SendAsync(client, HttpMethod.Post, "/api/operations/teams",
                   new { name = "Support", description = "Support team", memberUserIds = Array.Empty<string>() },
                   idempotencyKey: "team-1"))
        {
            Assert.Equal(HttpStatusCode.Created, teamReplay.StatusCode);
            Assert.True(teamReplay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        string queueId;
        using (var queue = await SendAsync(client, HttpMethod.Post, "/api/operations/queues",
                   new { name = "Intake" }, idempotencyKey: "queue-1"))
        {
            Assert.Equal(HttpStatusCode.Created, queue.StatusCode);
            using var body = JsonDocument.Parse(await queue.Content.ReadAsStringAsync());
            queueId = body.RootElement.GetProperty("queueId").GetString()!;
        }

        using (var timeline = await client.GetAsync("/api/operations/timeline"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            var timelineEventTypes = body.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("eventType").GetString())
                .ToArray();
            Assert.Contains("team.created", timelineEventTypes);
            Assert.Contains("queue.created", timelineEventTypes);
        }

        string operationId;
        using (var import = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   idempotencyKey: "import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        using (var operation = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Work item engagement",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, idempotencyKey: "op"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string workItemId;
        string etag;
        using (var create = await SendAsync(client, HttpMethod.Post, "/api/operations/work-items", new
               {
                   title = "Send welcome pack",
                   kind = "task",
                   operationId,
                   queueId,
                   priority = "high",
                   dueAt = "2026-12-23T10:00:00Z",
               }, idempotencyKey: "work-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            etag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(etag));
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
            Assert.Equal("open", body.RootElement.GetProperty("status").GetString());
            Assert.Equal("high", body.RootElement.GetProperty("priority").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(queueId, body.RootElement.GetProperty("queueId").GetString());
            Assert.Equal(operationId, body.RootElement.GetProperty("operationId").GetString());
        }

        using (var replay = await SendAsync(client, HttpMethod.Post, "/api/operations/work-items", new
               {
                   title = "Send welcome pack",
                   kind = "task",
                   operationId,
                   queueId,
                   priority = "high",
                   dueAt = "2026-12-23T10:00:00Z",
               }, idempotencyKey: "work-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out _));
        }

        using (var filtered = await client.GetAsync(
                   $"/api/operations/work-items?queueId={queueId}&operationId={operationId}&status=open&dueBefore=2026-12-24T00:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            using var body = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var patch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/work-items/{workItemId}",
                   new { title = "Send updated welcome pack", priority = "urgent" },
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
            etag = patch.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await patch.Content.ReadAsStringAsync());
            Assert.Equal("Send updated welcome pack", body.RootElement.GetProperty("title").GetString());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
        }

        using (var stalePatch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/work-items/{workItemId}",
                   new { title = "Stale" },
                   ifMatch: "\"stale-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stalePatch.StatusCode);
        }

        using (var assign = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/assign",
                   new { assigneeType = "team", assigneeId = teamId },
                   idempotencyKey: "assign-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
            etag = assign.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await assign.Content.ReadAsStringAsync());
            Assert.Equal("assigned", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(teamId, body.RootElement.GetProperty("assigneeId").GetString());
        }

        using (var secondAssign = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/assign",
                   new { assigneeType = "team", assigneeId = teamId },
                   idempotencyKey: "assign-2"))
        {
            Assert.Equal(HttpStatusCode.Conflict, secondAssign.StatusCode);
        }

        using (var transition = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/transition",
                   new { status = "in_progress" }, idempotencyKey: "transition-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, transition.StatusCode);
            etag = transition.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await transition.Content.ReadAsStringAsync());
            Assert.Equal("in_progress", body.RootElement.GetProperty("status").GetString());
        }

        string dependencyId;
        using (var createDependency = await SendAsync(client, HttpMethod.Post, "/api/operations/work-items", new
               {
                   title = "Dependency item",
                   operationId,
               }, idempotencyKey: "work-2"))
        {
            Assert.Equal(HttpStatusCode.Created, createDependency.StatusCode);
            using var body = JsonDocument.Parse(await createDependency.Content.ReadAsStringAsync());
            dependencyId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        // Complete is refused while a prerequisite dependency is unfinished.
        using (var addDep = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/dependencies",
                   new { dependsOnWorkItemId = dependencyId }, idempotencyKey: "dep-1"))
        {
            Assert.Equal(HttpStatusCode.OK, addDep.StatusCode);
            etag = addDep.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await addDep.Content.ReadAsStringAsync());
            var deps = body.RootElement.GetProperty("dependsOnWorkItemIds");
            Assert.Equal(1, deps.GetArrayLength());
        }

        using (var blockedComplete = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/complete",
                   new { }, idempotencyKey: "complete-blocked", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, blockedComplete.StatusCode);
        }

        using (var cycle = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{dependencyId}/dependencies",
                   new { dependsOnWorkItemId = workItemId }, idempotencyKey: "dep-cycle"))
        {
            Assert.Equal(HttpStatusCode.Conflict, cycle.StatusCode);
        }

        // A work item with an unfinished dependency cannot enter decision flow.
        using (var blockedDecision = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { prompt = "Approve early?" }, idempotencyKey: "decision-blocked", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, blockedDecision.StatusCode);
        }

        using (var removeDependency = await SendAsync(client, HttpMethod.Delete,
                   $"/api/operations/work-items/{workItemId}/dependencies/{dependencyId}",
                   null, idempotencyKey: "dep-remove", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.NoContent, removeDependency.StatusCode);
        }

        using (var refresh = await client.GetAsync($"/api/operations/work-items/{workItemId}"))
        {
            Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
            etag = refresh.Headers.ETag?.Tag ?? string.Empty;
        }

        string requestedDecision;
        using (var requestDecision = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { prompt = "Approve the welcome pack?" }, idempotencyKey: "decision-request", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Created, requestDecision.StatusCode);
            etag = requestDecision.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await requestDecision.Content.ReadAsStringAsync());
            requestedDecision = body.RootElement.GetProperty("decision").GetProperty("decisionId").GetString()!;
            Assert.Equal("open", body.RootElement.GetProperty("decision").GetProperty("status").GetString());
            Assert.Equal("waiting_for_decision", body.RootElement.GetProperty("workItem").GetProperty("status").GetString());
        }

        using (var recordDecision = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { decisionId = requestedDecision, outcome = "change_requested", note = "Add a note" },
                   idempotencyKey: "decision-record", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, recordDecision.StatusCode);
            etag = recordDecision.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await recordDecision.Content.ReadAsStringAsync());
            Assert.Equal("recorded", body.RootElement.GetProperty("decision").GetProperty("status").GetString());
            Assert.Equal("change_requested", body.RootElement.GetProperty("decision").GetProperty("outcome").GetString());
            Assert.Equal("in_progress", body.RootElement.GetProperty("workItem").GetProperty("status").GetString());
        }

        using (var recordAgain = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { decisionId = requestedDecision, outcome = "approved" },
                   idempotencyKey: "decision-record-2", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, recordAgain.StatusCode);
        }

        // A stale If-Match precondition returns the current work item.
        using (var stalePatch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/work-items/{workItemId}",
                   new { priority = "high" }, idempotencyKey: "stale-patch", ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stalePatch.StatusCode);
            using var staleBody = JsonDocument.Parse(await stalePatch.Content.ReadAsStringAsync());
            Assert.Equal("in_progress", staleBody.RootElement.GetProperty("current").GetProperty("status").GetString());
        }

        using (var decisions = await client.GetAsync(
                   $"/api/operations/work-items/{workItemId}/decisions"))
        {
            Assert.Equal(HttpStatusCode.OK, decisions.StatusCode);
            using var body = JsonDocument.Parse(await decisions.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var events = await client.GetAsync($"/api/operations/work-items/{workItemId}/events"))
        {
            Assert.Equal(HttpStatusCode.OK, events.StatusCode);
            using var body = JsonDocument.Parse(await events.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("items").GetArrayLength() >= 5);
        }

        // Finish dependency then complete.
        using (var depAssign = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{dependencyId}/assign",
                   new { assigneeType = "team", assigneeId = teamId },
                   idempotencyKey: "dep-assign"))
        {
            Assert.Equal(HttpStatusCode.OK, depAssign.StatusCode);
        }

        using (var depProgress = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{dependencyId}/transition",
                   new { status = "in_progress" }, idempotencyKey: "dep-progress"))
        {
            Assert.Equal(HttpStatusCode.OK, depProgress.StatusCode);
        }

        using (var depComplete = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{dependencyId}/complete",
                   new { }, idempotencyKey: "dep-complete"))
        {
            Assert.Equal(HttpStatusCode.OK, depComplete.StatusCode);
        }

        using (var complete = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/complete",
                   new { }, idempotencyKey: "complete-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
            using var body = JsonDocument.Parse(await complete.Content.ReadAsStringAsync());
            Assert.Equal("done", body.RootElement.GetProperty("status").GetString());
        }

        // Reassignment and cancellation mandatory audit events.
        string auditedItemId;
        string auditedEtag;
        using (var audited = await SendAsync(client, HttpMethod.Post, "/api/operations/work-items",
                   new { title = "Reassign and cancel", operationId },
                   idempotencyKey: "work-3"))
        {
            Assert.Equal(HttpStatusCode.Created, audited.StatusCode);
            auditedEtag = audited.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await audited.Content.ReadAsStringAsync());
            auditedItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var firstAssign = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{auditedItemId}/assign",
                   new { assigneeType = "team", assigneeId = teamId },
                   idempotencyKey: "audit-assign", ifMatch: auditedEtag))
        {
            Assert.Equal(HttpStatusCode.OK, firstAssign.StatusCode);
            auditedEtag = firstAssign.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var reassign = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{auditedItemId}/reassign",
                   new { assigneeType = "queue", assigneeId = queueId },
                   idempotencyKey: "audit-reassign", ifMatch: auditedEtag))
        {
            Assert.Equal(HttpStatusCode.OK, reassign.StatusCode);
            auditedEtag = reassign.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await reassign.Content.ReadAsStringAsync());
            Assert.Equal("queue", body.RootElement.GetProperty("assigneeType").GetString());
            Assert.Equal(queueId, body.RootElement.GetProperty("assigneeId").GetString());
        }

        using (var cancel = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{auditedItemId}/cancel",
                   new { reasonCode = "duplicate" }, idempotencyKey: "audit-cancel", ifMatch: auditedEtag))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            using var body = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
            Assert.Equal("cancelled", body.RootElement.GetProperty("status").GetString());
        }

        // Decision approval on an unassigned item returns to open, not in_progress.
        string unassignedItemId;
        string unassignedEtag;
        using (var unassigned = await SendAsync(client, HttpMethod.Post, "/api/operations/work-items",
                   new { title = "Decision before assignment", operationId },
                   idempotencyKey: "work-unassigned"))
        {
            Assert.Equal(HttpStatusCode.Created, unassigned.StatusCode);
            unassignedEtag = unassigned.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await unassigned.Content.ReadAsStringAsync());
            unassignedItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        string unassignedDecisionId;
        using (var requestDecision = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{unassignedItemId}/decision",
                   new { prompt = "Approve before assignment?" },
                   idempotencyKey: "unassigned-decision-request", ifMatch: unassignedEtag))
        {
            Assert.Equal(HttpStatusCode.Created, requestDecision.StatusCode);
            unassignedEtag = requestDecision.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await requestDecision.Content.ReadAsStringAsync());
            unassignedDecisionId = body.RootElement.GetProperty("decision").GetProperty("decisionId").GetString()!;
            Assert.Equal("waiting_for_decision", body.RootElement.GetProperty("workItem").GetProperty("status").GetString());
        }

        using (var approve = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{unassignedItemId}/decision",
                   new { decisionId = unassignedDecisionId, outcome = "approved" },
                   idempotencyKey: "unassigned-decision-record", ifMatch: unassignedEtag))
        {
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
            unassignedEtag = approve.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await approve.Content.ReadAsStringAsync());
            Assert.Equal("open", body.RootElement.GetProperty("workItem").GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("workItem").GetProperty("assigneeType").ValueKind);
        }

        using (var invalidProgress = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/work-items/{unassignedItemId}/transition",
                   new { status = "in_progress" },
                   idempotencyKey: "unassigned-progress", ifMatch: unassignedEtag))
        {
            Assert.Equal(HttpStatusCode.Conflict, invalidProgress.StatusCode);
        }

        using var auditResponse = await client.GetAsync("/api/audit/events?limit=200");
        Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
        var auditText = await auditResponse.Content.ReadAsStringAsync();
        using var audit = JsonDocument.Parse(auditText);
        var eventsArray = audit.RootElement.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("category").GetString() == "operations")
            .ToArray();
        var eventTypes = eventsArray
            .Select(item => item.GetProperty("eventType").GetString()!)
            .ToArray();
        foreach (var required in new[]
                 {
                     "work_item.created",
                     "work_item.assigned",
                     "work_item.reassigned",
                     "work_item.completed",
                     "work_item.cancelled",
                     "decision.recorded",
                 })
        {
            Assert.Contains(required, eventTypes);
        }

        Assert.DoesNotContain(eventTypes, type =>
            type is "team.created" or "queue.created" or "work_item.updated" or "work_item.dependency_added");
        Assert.DoesNotContain("Approve the welcome pack", auditText, StringComparison.Ordinal);
        Assert.DoesNotContain("Send welcome pack", auditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_item_routes_enforce_permissions_human_only_decisions_and_org_isolation()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        async Task CreateRoleUserAsync(string loginName, string role)
        {
            using var response = await SendNetworkAsync(owner, HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
                new
                {
                    displayName = loginName,
                    loginName,
                    password = loginName + "-pass-12345",
                    roles = new[] { role },
                }, ownerCsrf);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        await CreateRoleUserAsync("workcontrib", "contributor");
        await CreateRoleUserAsync("workmanager", "manager");
        await CreateRoleUserAsync("workviewer", "viewer");
        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "workviewer", "workviewer-pass-12345");
        using var contributor = Client(server);
        var (_, contributorCsrf) = await LoginAsync(contributor, "workcontrib", "workcontrib-pass-12345");
        using var manager = Client(server);
        var (_, managerCsrf) = await LoginAsync(manager, "workmanager", "workmanager-pass-12345");

        // Contributor can create work items but cannot manage teams/queues or assign or review decisions.
        using (var queueForbidden = await SendNetworkAsync(contributor, HttpMethod.Post, "/api/operations/queues",
                   new { name = "Contributor queue" }, contributorCsrf, "c-queue"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, queueForbidden.StatusCode);
        }

        string queueId;
        using (var queue = await SendNetworkAsync(manager, HttpMethod.Post, "/api/operations/queues",
                   new { name = "Manager queue" }, managerCsrf, "m-queue"))
        {
            Assert.Equal(HttpStatusCode.Created, queue.StatusCode);
            using var body = JsonDocument.Parse(await queue.Content.ReadAsStringAsync());
            queueId = body.RootElement.GetProperty("queueId").GetString()!;
        }

        string teamId;
        using (var team = await SendNetworkAsync(manager, HttpMethod.Post, "/api/operations/teams",
                   new { name = "Manager team" }, managerCsrf, "m-team"))
        {
            Assert.Equal(HttpStatusCode.Created, team.StatusCode);
            using var body = JsonDocument.Parse(await team.Content.ReadAsStringAsync());
            teamId = body.RootElement.GetProperty("teamId").GetString()!;
        }

        using (var viewerTeam = await SendNetworkAsync(viewer, HttpMethod.Post, "/api/operations/teams",
                   new { name = "Viewer team" }, viewerCsrf, "v-team"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerTeam.StatusCode);
        }

        string workItemId;
        using (var create = await SendNetworkAsync(contributor, HttpMethod.Post, "/api/operations/work-items",
                   new { title = "Contributor task", queueId }, contributorCsrf, "c-work"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var viewerCreate = await SendNetworkAsync(viewer, HttpMethod.Post, "/api/operations/work-items",
                   new { title = "Viewer task" }, viewerCsrf, "v-work"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);
        }

        using (var contributorAssign = await SendNetworkAsync(contributor, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/assign",
                   new { assigneeType = "team", assigneeId = teamId }, contributorCsrf, "c-assign"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorAssign.StatusCode);
        }

        using (var contributorDecision = await SendNetworkAsync(contributor, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { prompt = "Contributor decision?" }, contributorCsrf, "c-decision"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorDecision.StatusCode);
        }

        using (var managerAssign = await SendNetworkAsync(manager, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/assign",
                   new { assigneeType = "team", assigneeId = teamId }, managerCsrf, "m-assign"))
        {
            Assert.Equal(HttpStatusCode.OK, managerAssign.StatusCode);
        }

        // Unassigning through transition also requires the assignment permission.
        using (var contributorUnassign = await SendNetworkAsync(contributor, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/transition",
                   new { status = "open" }, contributorCsrf, "c-unassign"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorUnassign.StatusCode);
        }

        // Service identities cannot record decisions even with manager role attachment.
        using (var service = await SendNetworkAsync(owner, HttpMethod.Post,
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
                   new
                   {
                       name = "ops-service",
                       roles = new[] { "manager" },
                       scopes = new[] { "read" },
                   }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, service.StatusCode);
            using var body = JsonDocument.Parse(await service.Content.ReadAsStringAsync());
            var token = body.RootElement.GetProperty("token").GetString()!;
            using var serviceClient = Client(server);
            serviceClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
            using var serviceDecision = await SendAsync(serviceClient, HttpMethod.Post,
                $"/api/operations/work-items/{workItemId}/decision",
                new { prompt = "Service decision?" }, idempotencyKey: "svc-decision");
            Assert.Equal(HttpStatusCode.Forbidden, serviceDecision.StatusCode);
            using var serviceWrite = await SendAsync(serviceClient, HttpMethod.Post,
                "/api/operations/work-items", new { title = "Service task" },
                idempotencyKey: "svc-work");
            Assert.Equal(HttpStatusCode.Forbidden, serviceWrite.StatusCode);
        }

        // Organization isolation hides cross-organization ids.
        string orgB;
        using (var createdOrg = await SendNetworkAsync(owner, HttpMethod.Post, "/api/organizations",
                   new { name = "Other work org" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var body = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var switchOrg = await SendNetworkAsync(owner, HttpMethod.Put, "/api/organizations/active",
                   new { organizationId = orgB }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var crossGet = await owner.GetAsync($"/api/operations/work-items/{workItemId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossGet.StatusCode);
        }

        using (var crossTeam = await owner.GetAsync($"/api/operations/teams/{teamId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossTeam.StatusCode);
        }

        using (var crossQueue = await owner.GetAsync($"/api/operations/queues/{queueId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossQueue.StatusCode);
        }

        using (var crossPatch = await SendNetworkAsync(owner, HttpMethod.Patch,
                   $"/api/operations/work-items/{workItemId}", new { title = "Cross" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossPatch.StatusCode);
        }

        using (var list = await owner.GetAsync("/api/operations/work-items"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(0, body.RootElement.GetProperty("items").GetArrayLength());
        }
    }

    private static WorkItemRecord CreateWorkItem(
        OperationsStore store,
        string organizationId,
        string title,
        DateTimeOffset now)
    {
        return store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput("task", title, null, null, null, null, null, null, null),
            Owner,
            now).Current;
    }

    private static string CreateOperation(
        OperationsStore store,
        string organizationId,
        string label)
    {
        var schema = new OperationTypeDefinitionSchema(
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
            null);
        var draft = new OperationTypeDefinitionDraft("engagement", label, null, schema);
        _ = store.CreateOperationTypeDraft(organizationId, draft, BaseTime);
        _ = store.PublishOperationType(organizationId, "engagement", 1, BaseTime.AddSeconds(1));
        return store.CreateOperation(
            organizationId,
            "engagement",
            1,
            label + " operation",
            null,
            null,
            null,
            null,
            null,
            Owner,
            BaseTime.AddSeconds(2)).OperationId;
    }

    private static int CountTimelineRows(
        OperationsStore store,
        string organizationId,
        string entityType,
        string entityId)
    {
        using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM operation_timeline
            WHERE organization_id = $organization
              AND entity_type = $entityType AND entity_id = $id;
            """;
        command.Parameters.AddWithValue("$organization", organizationId);
        command.Parameters.AddWithValue("$entityType", entityType);
        command.Parameters.AddWithValue("$id", entityId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null,
        string? ifMatch = null)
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

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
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
                "storyforge-operations-work-" + Guid.NewGuid().ToString("N"));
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
