using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Phase 4 exit proof. Covers organization time zones, calendars and DST,
/// calendar-aware business deadlines and service windows, derived at-risk
/// escalation and permanent breach facts, time-trigger restart survival,
/// shared as-of views and organization isolation.
/// </summary>
public sealed class OperationsPhase4ExitProofTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Organization_time_zone_and_calendars_are_validated_isolated_and_audited()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));

        Assert.Equal("UTC", store.GetOrganizationTimeZone("org_a").TimeZone);
        var changed = store.SetOrganizationTimeZone(
            "org_a", "America/New_York", Owner, BaseTime);
        Assert.True(changed.Changed);
        Assert.Equal("UTC", changed.Previous.TimeZone);
        Assert.Equal("America/New_York", changed.Current.TimeZone);
        Assert.Equal("UTC", store.GetOrganizationTimeZone("org_b").TimeZone);
        Assert.Throws<OperationsValidationException>(() =>
            store.SetOrganizationTimeZone("org_a", "Eastern Standard Time", Owner, BaseTime));
        Assert.Throws<OperationsValidationException>(() =>
            store.SetOrganizationTimeZone("org_a", "Not/AZone", Owner, BaseTime));

        Assert.Contains(
            RbacCatalog.PermissionsForRole(RbacRoles.Manager),
            permission => permission == RbacPermissions.OperationsResourcesManage);
        Assert.Contains(
            RbacPermissions.OperationsResourcesManage,
            RbacPermissions.OrganizationScoped);
        Assert.DoesNotContain(
            RbacCatalog.PermissionsForScopes(["run", "approve", "agent"]),
            permission => permission == RbacPermissions.OperationsResourcesManage);

        var calendar = store.CreateCalendar(
            "org_a",
            CalendarInput(
                name: "New York weekdays",
                timeZone: "America/New_York",
                weeklyWindows:
                [
                    new("mon", "09:00", "17:00"),
                    new("tue", "09:00", "17:00"),
                    new("wed", "09:00", "17:00"),
                    new("thu", "09:00", "17:00"),
                    new("fri", "09:00", "17:00"),
                ],
                dateOverrides: [new("2026-12-24", [new("09:00", "13:00")], "holiday_eve")],
                datedExceptions: [new("2026-12-26", [new("10:00", "12:00")], "stocktake")],
                closures: [new("2026-12-25", "2026-12-25", "holiday")]),
            Owner,
            BaseTime).Current!;
        Assert.Equal("America/New_York", calendar.TimeZone);
        Assert.Equal(5, calendar.WeeklyWindows.Count);
        Assert.Single(calendar.DateOverrides);
        Assert.Single(calendar.DatedExceptions);
        Assert.Single(calendar.Closures);
        Assert.Single(store.ListCalendars("org_a"));
        Assert.Empty(store.ListCalendars("org_b"));
        Assert.NotNull(store.GetCalendar("org_a", calendar.CalendarId));
        Assert.Null(store.GetCalendar("org_b", calendar.CalendarId));
        Assert.Null(store.UpdateCalendar(
            "org_b", calendar.CalendarId,
            CalendarInput(name: "Hijack", timeZone: "UTC"), null, Owner, BaseTime));
        Assert.Null(store.DeleteCalendar("org_b", calendar.CalendarId, null, Owner, BaseTime));

        var updated = store.UpdateCalendar(
            "org_a",
            calendar.CalendarId,
            new OperationsCalendarWriteInput(
                null, null, false, null, null, null, null,
                [new("2026-12-25", "2026-12-31", "shutdown")]),
            null,
            Owner,
            BaseTime.AddMinutes(1))!.Current!;
        Assert.Equal(calendar.Name, updated.Name);
        Assert.Equal(2, updated.Version);
        Assert.Single(updated.Closures);
        Assert.Equal("2026-12-31", updated.Closures[0].EndDate);
        Assert.Contains(
            store.ListOrganizationTimeline("org_a", 50),
            entry => entry.EventType == "calendar.changed");

        Assert.Throws<OperationsValidationException>(() => store.CreateCalendar(
            "org_a",
            CalendarInput(
                name: "Bad timezone",
                timeZone: "Pacific Standard Time",
                weeklyWindows: [new("mon", "09:00", "17:00")]),
            Owner,
            BaseTime));
        Assert.Throws<OperationsValidationException>(() => store.CreateCalendar(
            "org_a",
            CalendarInput(
                name: "Overlap",
                timeZone: "UTC",
                weeklyWindows:
                [
                    new("mon", "09:00", "12:00"),
                    new("mon", "11:30", "17:00"),
                ]),
            Owner,
            BaseTime));
        Assert.Throws<OperationsValidationException>(() => store.CreateCalendar(
            "org_a",
            CalendarInput(
                name: "Backwards",
                timeZone: "UTC",
                weeklyWindows: [new("mon", "17:00", "09:00")]),
            Owner,
            BaseTime));
    }

    [Fact]
    public void Dst_spring_and_fall_local_times_resolve_deterministically()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var springCalendar = CalendarRecord(
            "America/New_York",
            [new("sun", "02:30", "03:30")]);
        var springDate = new DateOnly(2026, 3, 8);
        var springStart = OperationsCalendarResolver.ResolveLocal(zone, springDate, 150);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), springStart);
        var springWindows = OperationsCalendarResolver.GetOpenWindows(springCalendar, springDate);
        var springWindow = Assert.Single(springWindows);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), springWindow.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero), springWindow.EndUtc);

        var fallCalendar = CalendarRecord(
            "America/New_York",
            [new("sun", "01:30", "02:30")]);
        var fallDate = new DateOnly(2026, 11, 1);
        var fallStart = OperationsCalendarResolver.ResolveLocal(zone, fallDate, 90);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), fallStart);
        var fallWindow = Assert.Single(
            OperationsCalendarResolver.GetOpenWindows(fallCalendar, fallDate));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), fallWindow.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 7, 30, 0, TimeSpan.Zero), fallWindow.EndUtc);

        var open = CalendarRecord("UTC", [new("mon", "09:00", "17:00")]);
        Assert.True(OperationsCalendarResolver.IsOpenAt(
            open, new DateTimeOffset(2026, 1, 19, 10, 0, 0, TimeSpan.Zero)));
        Assert.False(OperationsCalendarResolver.IsOpenAt(
            open, new DateTimeOffset(2026, 1, 18, 10, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Business_deadlines_follow_calendar_closures_overrides_and_later_changes()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var operation = CreateOperation(store, "org_a", BaseTime);
        var calendar = store.CreateCalendar(
            "org_a",
            CalendarInput(
                name: "NY weekdays",
                timeZone: "America/New_York",
                weeklyWindows:
                [
                    new("mon", "09:00", "17:00"),
                    new("tue", "09:00", "17:00"),
                    new("wed", "09:00", "17:00"),
                    new("thu", "09:00", "17:00"),
                    new("fri", "09:00", "17:00"),
                ],
                closures: [new("2026-01-19", "2026-01-19", "holiday")]),
            Owner,
            BaseTime).Current!;

        var anchor = new DateTimeOffset(2026, 1, 16, 20, 0, 0, TimeSpan.Zero);
        var businessDays = store.CreateCommitment(
            "org_a",
            operation.OperationId,
            "delivery",
            "Two business days",
            null,
            null,
            null,
            "America/New_York",
            null,
            Owner,
            anchor,
            calendar.CalendarId,
            CommitmentDeadlineKinds.BusinessDays,
            2)!.Current;
        Assert.Equal(CommitmentDeadlineKinds.BusinessDays, businessDays.DeadlineKind);
        Assert.Equal(2, businessDays.DeadlineAmount);
        Assert.Equal(anchor, businessDays.DeadlineAnchorAt);
        Assert.Equal(new DateTimeOffset(2026, 1, 20, 22, 0, 0, TimeSpan.Zero), businessDays.DueAt);
        Assert.Equal(businessDays.DueAt, businessDays.EffectiveDueAt);

        var businessHours = store.CreateCommitment(
            "org_a",
            operation.OperationId,
            "delivery",
            "Three business hours",
            null,
            null,
            null,
            "America/New_York",
            null,
            Owner,
            anchor,
            calendar.CalendarId,
            CommitmentDeadlineKinds.BusinessHours,
            3)!.Current;
        Assert.Equal(new DateTimeOffset(2026, 1, 20, 15, 0, 0, TimeSpan.Zero), businessHours.DueAt);

        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "No calendar",
            null, null, null, "UTC", null, Owner, anchor,
            null, CommitmentDeadlineKinds.BusinessDays, 1));
        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Fixed plus business",
            anchor, null, null, "UTC", null, Owner, anchor,
            calendar.CalendarId, CommitmentDeadlineKinds.BusinessDays, 1));
        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Amount without kind",
            anchor, null, null, "UTC", null, Owner, anchor,
            calendar.CalendarId, null, 2));

        // A later calendar change moves the effective due date without
        // rewriting the stored deadline snapshot or anchor.
        store.UpdateCalendar(
            "org_a",
            calendar.CalendarId,
            new OperationsCalendarWriteInput(
                null, null, false, null, null, null, null,
                [
                    new("2026-01-19", "2026-01-19", "holiday"),
                    new("2026-01-20", "2026-01-20", "weather"),
                ]),
            null,
            Owner,
            anchor.AddMinutes(10));
        var moved = store.GetCommitment(
            "org_a", operation.OperationId, businessDays.CommitmentId)!;
        Assert.Equal(businessDays.DueAt, moved.DueAt);
        Assert.Equal(
            new DateTimeOffset(2026, 1, 21, 22, 0, 0, TimeSpan.Zero),
            moved.EffectiveDueAt);
        Assert.DoesNotContain(
            store.ListCommitmentsDueBetween(
                "org_a",
                new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 20, 23, 59, 0, TimeSpan.Zero)),
            item => item.CommitmentId == businessDays.CommitmentId);
        Assert.Contains(
            store.ListCommitmentsDueBetween(
                "org_a",
                new DateTimeOffset(2026, 1, 21, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 21, 23, 59, 0, TimeSpan.Zero)),
            item => item.CommitmentId == businessDays.CommitmentId);

        // A service window must fit inside one open calendar window when
        // written, and a later closure becomes a derived calendar conflict.
        var openStart = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
        var openEnd = new DateTimeOffset(2026, 12, 22, 21, 0, 0, TimeSpan.Zero);
        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Outside hours",
            null,
            new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero),
            openEnd,
            "America/New_York", null, Owner, BaseTime,
            calendar.CalendarId));
        var serviceWindow = store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Service window",
            null,
            openStart,
            openEnd,
            "America/New_York", null, Owner, BaseTime,
            calendar.CalendarId)!.Current;
        store.UpdateCalendar(
            "org_a",
            calendar.CalendarId,
            new OperationsCalendarWriteInput(
                null, null, false, null, null, null, null,
                [
                    new("2026-01-19", "2026-01-19", "holiday"),
                    new("2026-01-20", "2026-01-20", "weather"),
                    new("2026-12-22", "2026-12-22", "closed"),
                ]),
            null,
            Owner,
            BaseTime);
        var conflict = store.GetAtRiskView("org_a", BaseTime.AddMinutes(1));
        var conflictItem = Assert.Single(
            conflict.Items,
            item => item.Commitment.CommitmentId == serviceWindow.CommitmentId);
        Assert.Equal("at_risk", conflictItem.RiskStatus);
        Assert.Equal("calendar_conflict", conflictItem.ReasonCode);
    }

    [Fact]
    public async Task At_risk_escalates_once_through_rules_and_breach_stays_after_fulfillment()
    {
        using var data = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var kit = Setup(data.Path);
        var operation = CreateOperation(kit.Ops, kit.Org, now);
        var calendar = kit.Ops.CreateCalendar(
            kit.Org,
            CalendarInput(
                name: "Always open",
                timeZone: "UTC",
                weeklyWindows:
                [
                    new("mon", "08:00", "18:00"),
                    new("tue", "08:00", "18:00"),
                    new("wed", "08:00", "18:00"),
                    new("thu", "08:00", "18:00"),
                    new("fri", "08:00", "18:00"),
                    new("sat", "08:00", "18:00"),
                    new("sun", "08:00", "18:00"),
                ]),
            Owner,
            now).Current!;
        var policy = kit.Ops.UpsertCommitmentRiskPolicy(
            kit.Org, null, 3600, false, Owner, now);
        Assert.True(policy.Changed);
        var commitment = kit.Ops.CreateCommitment(
            kit.Org,
            operation.OperationId,
            "delivery",
            "At risk promise",
            now.AddMinutes(30),
            null,
            null,
            "UTC",
            null,
            Owner,
            now,
            calendar.CalendarId)!.Current;
        Assert.Equal(commitment.CommitmentId, kit.Ops.GetCommitment(
            kit.Org, operation.OperationId, commitment.CommitmentId)!.CommitmentId);

        var escalated = CreateEnabledEventRule(
            kit,
            operation.OperationId,
            "commitment.at_risk",
            "Escalate at risk",
            now);
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);

        var first = kit.Ops.EvaluateCommitmentRisk(now);
        Assert.True(first.AtRiskEventsRecorded >= 1);
        Assert.Equal(0, kit.Ops.EvaluateCommitmentRisk(now.AddSeconds(5)).AtRiskEventsRecorded);
        var view = kit.Ops.GetAtRiskView(kit.Org, now);
        var riskItem = Assert.Single(
            view.Items,
            item => item.Commitment.CommitmentId == commitment.CommitmentId);
        Assert.Equal("at_risk", riskItem.RiskStatus);
        Assert.Equal("deadline_approaching", riskItem.ReasonCode);

        var runner = new OperationsRuleRunner(kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, kit.Ops.EnqueueEventRuleRuns(now.AddSeconds(2)));
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, escalated.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal(0, kit.Ops.EnqueueEventRuleRuns(now.AddSeconds(3)));
        Assert.Equal(0, await runner.ProcessOnceAsync());
        Assert.Single(kit.Ops.ListRuleRuns(kit.Org, escalated.RuleId));

        var atRiskEvents = kit.Ops.ListOrganizationTimeline(kit.Org, 100)
            .Where(entry => entry.EventType == "commitment.at_risk")
            .ToArray();
        Assert.Single(atRiskEvents);
        using (var metadata = JsonDocument.Parse(atRiskEvents[0].MetadataJson))
        {
            Assert.Equal(
                $"commitment.at_risk:{commitment.CommitmentId}:deadline_approaching:{now.AddMinutes(30).ToUnixTimeSeconds()}",
                metadata.RootElement.GetProperty("conditionKey").GetString());
        }

        // Time moves past the deadline: one permanent breach, one event.
        var afterDue = now.AddMinutes(31);
        var breached = kit.Ops.EvaluateCommitmentRisk(afterDue);
        Assert.Equal(1, breached.BreachesRecorded);
        Assert.Equal(0, kit.Ops.EvaluateCommitmentRisk(afterDue.AddMinutes(1)).BreachesRecorded);
        var current = kit.Ops.GetCommitment(
            kit.Org, operation.OperationId, commitment.CommitmentId)!;
        Assert.Equal(CommitmentStates.Breached, current.State);
        Assert.NotNull(current.BreachedAt);
        Assert.Single(kit.Ops.ListOrganizationTimeline(kit.Org, 100),
            entry => entry.EventType == "commitment.breached");
        var historical = Assert.Single(
            kit.Ops.GetAtRiskView(kit.Org, now.AddSeconds(10)).Items,
            item => item.Commitment.CommitmentId == commitment.CommitmentId);
        Assert.Equal("at_risk", historical.RiskStatus);
        Assert.Null(historical.BreachedAt);

        var fulfilled = kit.Ops.FulfillCommitment(
            kit.Org,
            operation.OperationId,
            commitment.CommitmentId,
            null,
            Owner,
            afterDue.AddMinutes(2))!.Current;
        Assert.Equal(CommitmentStates.Fulfilled, fulfilled.State);
        Assert.NotNull(fulfilled.BreachedAt);
        Assert.Equal(0, kit.Ops.EvaluateCommitmentRisk(afterDue.AddMinutes(3)).BreachesRecorded);
        Assert.Single(kit.Ops.ListOrganizationTimeline(kit.Org, 100),
            entry => entry.EventType == "commitment.breached");
        var permanent = Assert.Single(
            kit.Ops.GetAtRiskView(kit.Org, afterDue.AddMinutes(3)).Items,
            item => item.Commitment.CommitmentId == commitment.CommitmentId);
        Assert.Equal("breached", permanent.RiskStatus);
    }

    [Fact]
    public async Task At_risk_rule_requests_one_workflow_run_through_outbox_with_fake_runtime()
    {
        using var data = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var kit = Setup(data.Path);
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);
        var operation = CreateOperation(kit.Ops, kit.Org, now);
        var project = kit.Projects.CreateInOrganization(
            "Phase 4 exit project", null, null, "user_owner", kit.Org);
        var calendar = kit.Ops.CreateCalendar(
            kit.Org,
            CalendarInput(
                name: "UTC weekdays",
                timeZone: "UTC",
                weeklyWindows:
                [
                    new("mon", "09:00", "17:00"),
                    new("tue", "09:00", "17:00"),
                    new("wed", "09:00", "17:00"),
                    new("thu", "09:00", "17:00"),
                    new("fri", "09:00", "17:00"),
                    new("sat", "09:00", "17:00"),
                    new("sun", "09:00", "17:00"),
                ]),
            Owner,
            now).Current!;
        kit.Ops.UpsertCommitmentRiskPolicy(kit.Org, null, 3600, false, Owner, now);
        _ = kit.Ops.CreateCommitment(
            kit.Org,
            operation.OperationId,
            "delivery",
            "At risk workflow promise",
            now.AddMinutes(30),
            null,
            null,
            "UTC",
            null,
            Owner,
            now,
            calendar.CalendarId)!.Current;
        var rule = CreateEnabledWorkflowRule(kit, project.ProjectId, now);

        Assert.True(kit.Ops.EvaluateCommitmentRisk(now).AtRiskEventsRecorded >= 1);
        Assert.Equal(1, kit.Ops.EnqueueEventRuleRuns(now.AddSeconds(1)));
        var runner = new OperationsRuleRunner(kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal("actions_applied", run.Outcome);
        Assert.Equal(0, kit.Ops.EnqueueEventRuleRuns(now.AddSeconds(2)));
        Assert.Equal(0, await runner.ProcessOnceAsync());

        var (dispatcher, workflowRuns, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
        var (restarted, restartedRuns, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(0, await restarted.DispatchOnceAsync());
        var workflowRun = Assert.Single(
            restartedRuns.ListRuns(50, 0, project.ProjectId));
        Assert.Equal($"rule:{run.RuleRunId}:0", workflowRun.RequestKey);
        Assert.Equal(kit.Org, workflowRun.OrganizationId);
        Assert.Equal(
            kit.Identity.ServiceIdentityId,
            workflowRun.ExecutingServiceIdentityId);
        Assert.Single(workflowRuns.ListRuns(50, 0, project.ProjectId));
        Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
    }

    [Fact]
    public async Task Stale_at_risk_alerts_clear_and_timers_survive_restart()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var operation = CreateOperation(kit.Ops, kit.Org, BaseTime);
        kit.Ops.UpsertCommitmentRiskPolicy(kit.Org, null, 3600, false, Owner, BaseTime);
        var commitment = kit.Ops.CreateCommitment(
            kit.Org,
            operation.OperationId,
            "delivery",
            "Movable promise",
            BaseTime.AddMinutes(30),
            null,
            null,
            "UTC",
            null,
            Owner,
            BaseTime)!.Current;
        var before = kit.Ops.GetAtRiskView(kit.Org, BaseTime);
        Assert.Contains(before.Items, item =>
            item.Commitment.CommitmentId == commitment.CommitmentId
            && item.ReasonCode == "deadline_approaching");

        var moved = kit.Ops.ChangeCommitmentDue(
            kit.Org,
            operation.OperationId,
            commitment.CommitmentId,
            new CommitmentDueInput(
                DueAt: BaseTime.AddHours(4),
                ServiceWindowStart: null,
                ServiceWindowEnd: null,
                TimeZone: "UTC",
                CalendarId: null,
                DeadlineKind: null,
                DeadlineAmount: null),
            null,
            Owner,
            BaseTime.AddMinutes(1))!.Current;
        Assert.Equal(BaseTime.AddHours(4), moved.DueAt);
        Assert.DoesNotContain(
            kit.Ops.GetAtRiskView(kit.Org, BaseTime.AddMinutes(1)).Items,
            item => item.Commitment.CommitmentId == commitment.CommitmentId);
        Assert.Empty(kit.Ops.GetAtRiskView("org_b", BaseTime.AddMinutes(1)).Items);

        var runner = new OperationsRuleRunner(kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        var breachTime = BaseTime.AddHours(4).AddSeconds(1);
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(breachTime.AddSeconds(-2)));
        var restarted = new OperationsRuleRunner(kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        await restarted.ProcessTimeTriggersOnceAsync(breachTime);
        await restarted.ProcessTimeTriggersOnceAsync(breachTime.AddSeconds(5));
        var reopened = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var afterRestart = new OperationsRuleRunner(
            reopened, kit.Rbac, kit.Trail, kit.Diagnostics);
        await afterRestart.ProcessTimeTriggersOnceAsync(breachTime.AddSeconds(10));
        var current = reopened.GetCommitment(
            kit.Org, operation.OperationId, commitment.CommitmentId)!;
        Assert.Equal(CommitmentStates.Breached, current.State);
        Assert.Single(reopened.ListOrganizationTimeline(kit.Org, 100),
            entry => entry.EventType == "commitment.breached");
    }

    [Fact]
    public void Risk_policy_views_and_bottlenecks_are_asof_scoped_and_org_isolated()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        store.SetOrganizationTimeZone("org_a", "America/New_York", Owner, BaseTime);
        var operation = CreateOperation(store, "org_a", BaseTime);
        var queue = store.CreateQueue("org_a", "Intake", null, null, Owner, BaseTime).Current;
        var workItem = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "Old open item",
                null,
                "normal",
                operation.OperationId,
                queue.QueueId,
                BaseTime.AddHours(-1),
                null,
                null),
            Owner,
            BaseTime.AddHours(-2)).Current;
        _ = store.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "Upcoming item",
                null,
                "normal",
                operation.OperationId,
                queue.QueueId,
                BaseTime.AddHours(1),
                null,
                null),
            Owner,
            BaseTime.AddMinutes(-30)).Current;
        var decision = store.CreateWorkItemDecision(
            "org_a",
            workItem.WorkItemId,
            "Approve intake?",
            BaseTime.AddMinutes(-10),
            null,
            null,
            null,
            null,
            Owner,
            BaseTime);
        Assert.NotNull(decision);
        var commitment = store.CreateCommitment(
            "org_a",
            operation.OperationId,
            "delivery",
            "At risk promise",
            BaseTime.AddHours(4),
            null,
            null,
            "UTC",
            null,
            Owner,
            BaseTime)!.Current;

        var defaultPolicy = store.UpsertCommitmentRiskPolicy(
            "org_a", null, 0, false, Owner, BaseTime);
        Assert.True(defaultPolicy.Changed);
        var typePolicy = store.UpsertCommitmentRiskPolicy(
            "org_a", "engagement", 3600, true, Owner, BaseTime);
        Assert.True(typePolicy.Changed);
        Assert.Throws<OperationsValidationException>(() =>
            store.UpsertCommitmentRiskPolicy("org_a", null, -1, false, Owner, BaseTime));
        Assert.Throws<OperationsValidationException>(() =>
            store.UpsertCommitmentRiskPolicy("org_a", "missing_type", 60, false, Owner, BaseTime));
        var policyView = store.GetRiskPolicyView("org_a");
        Assert.Equal(0, policyView.DefaultPolicy.AtRiskLeadSeconds);
        var overridePolicy = Assert.Single(
            policyView.OperationTypePolicies,
            item => item.OperationTypeKey == "engagement");
        Assert.Equal(3600, overridePolicy.AtRiskLeadSeconds);
        Assert.True(overridePolicy.RequireIncompleteWork);
        Assert.Empty(store.GetRiskPolicyView("org_b").OperationTypePolicies);

        // Incomplete work exists, so the operation-type override applies.
        Assert.Empty(store.GetAtRiskView("org_a", BaseTime.AddHours(1)).Items);
        var risk = store.GetAtRiskView("org_a", BaseTime.AddHours(3).AddMinutes(30));
        Assert.Equal("America/New_York", risk.TimeZone);
        var riskItem = Assert.Single(
            risk.Items,
            item => item.Commitment.CommitmentId == commitment.CommitmentId);
        Assert.Equal("engagement", riskItem.OperationTypeKey);
        Assert.Equal("deadline_approaching", riskItem.ReasonCode);
        Assert.Empty(store.GetAtRiskView("org_b", BaseTime).Items);
        Assert.Empty(store.GetBottleneckView("org_b", BaseTime).Queues);

        var bottlenecks = store.GetBottleneckView("org_a", BaseTime);
        Assert.Equal("America/New_York", bottlenecks.TimeZone);
        Assert.Equal(2, bottlenecks.OpenWorkItems);
        Assert.Equal(1, bottlenecks.OverdueWorkItems);
        Assert.Equal(1, bottlenecks.UpcomingDueWorkItems);
        Assert.Equal(0, bottlenecks.OverdueCommitments);
        Assert.Equal(
            1,
            store.GetBottleneckView("org_a", BaseTime.AddHours(4).AddMinutes(1))
                .OverdueCommitments);
        Assert.Equal(1, bottlenecks.OpenDecisions);
        Assert.True(bottlenecks.OldestOpenAgeSeconds >= 2 * 60 * 60);
        var queueMetric = Assert.Single(bottlenecks.Queues);
        Assert.Equal(queue.QueueId, queueMetric.QueueId);
        Assert.Equal(2, queueMetric.OpenItems);
        Assert.Equal(1, queueMetric.OverdueItems);
        Assert.Equal(1, queueMetric.WaitingDecisions);
        Assert.Empty(store.GetBottleneckView("org_b", BaseTime).Queues);

        // Timer records the breach; later fulfillment keeps the permanent row.
        Assert.Equal(
            1,
            store.EvaluateCommitmentRisk(BaseTime.AddHours(4).AddMinutes(1))
                .BreachesRecorded);
        store.FulfillCommitment(
            "org_a",
            operation.OperationId,
            commitment.CommitmentId,
            null,
            Owner,
            BaseTime.AddHours(4).AddMinutes(2));
        var retained = Assert.Single(
            store.GetAtRiskView("org_a", BaseTime.AddHours(4).AddMinutes(3)).Items,
            item => item.Commitment.CommitmentId == commitment.CommitmentId);
        Assert.Equal("breached", retained.RiskStatus);
    }

    private static OperationsCalendarWriteInput CalendarInput(
        string? name,
        string? timeZone,
        IReadOnlyList<OperationsCalendarWeeklyWindow>? weeklyWindows = null,
        IReadOnlyList<OperationsCalendarDateOverride>? dateOverrides = null,
        IReadOnlyList<OperationsCalendarDatedException>? datedExceptions = null,
        IReadOnlyList<OperationsCalendarClosure>? closures = null) =>
        new(
            name,
            null,
            false,
            timeZone,
            weeklyWindows ?? [],
            dateOverrides ?? [],
            datedExceptions ?? [],
            closures ?? []);

    private static OperationsCalendarRecord CalendarRecord(
        string timeZone,
        IReadOnlyList<OperationsCalendarWeeklyWindow> weeklyWindows) =>
        new(
            "cal_1",
            "org_a",
            "Test calendar",
            null,
            timeZone,
            weeklyWindows,
            [],
            [],
            [],
            1,
            BaseTime,
            BaseTime);

    private static OperationRecord CreateOperation(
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
        return store.CreateOperation(
            organizationId,
            "engagement",
            1,
            "Phase 4 operation",
            null,
            null,
            null,
            null,
            null,
            Owner,
            now.AddSeconds(2));
    }

    private static RuleRecord CreateEnabledEventRule(
        TestKit kit,
        string operationId,
        string eventType,
        string name,
        DateTimeOffset now)
    {
        var draft = new RuleDraft(
            name,
            null,
            new RuleTriggerDefinition(
                "event", EventType: eventType, Source: "system"),
            [],
            [
                new RuleActionDefinition(
                    "work_item.create",
                    new Dictionary<string, JsonElement>
                    {
                        ["operationId"] = JsonSerializer.SerializeToElement(
                            operationId, OperationsJson.Options),
                    }),
            ],
            kit.Identity.ServiceIdentityId);
        var rule = kit.Ops.CreateRule(kit.Org, draft, "user_owner", now);
        kit.Ops.SetRuleStatus(kit.Org, rule.RuleId, true, rule.UpdatedAt, now);
        return kit.Ops.GetRule(kit.Org, rule.RuleId)!;
    }

    private static TestKit Setup(string data)
    {
        var security = new SecurityStore(Path.Combine(data, "app.db"));
        var projects = new ProjectStore(Path.Combine(data, "projects.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization(
            "Phase 4 exit org", null, "user_owner");
        var identity = security.CreateServiceIdentity(
            organization.OrganizationId,
            "automation",
            null,
            [RbacRoles.Manager],
            "user_owner",
            "tok_" + Guid.NewGuid().ToString("N"),
            "sf_test",
            "hash_" + Guid.NewGuid().ToString("N"),
            ["read"],
            null);
        var ops = new OperationsStore(Path.Combine(data, "operations.db"));
        var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
        var trail = new AuditTrail(new AuditService(auditStore), data);
        var diagnostics = new WorkflowRunStore(
            Path.Combine(data, "run-diagnostics.db"));
        return new TestKit(
            projects,
            rbac,
            organization.OrganizationId,
            identity,
            ops,
            trail,
            diagnostics);
    }

    private static RuleRecord CreateEnabledWorkflowRule(
        TestKit kit,
        string projectId,
        DateTimeOffset now)
    {
        var draft = new RuleDraft(
            "Escalate at risk to workflow",
            null,
            new RuleTriggerDefinition(
                "event", EventType: "commitment.at_risk", Source: "system"),
            [],
            [
                new RuleActionDefinition(
                    "workflow.run.request",
                    new Dictionary<string, JsonElement>
                    {
                        ["projectId"] = JsonSerializer.SerializeToElement(
                            projectId, OperationsJson.Options),
                    },
                    new Dictionary<string, JsonElement>
                    {
                        ["workflowId"] = JsonSerializer.SerializeToElement(
                            "example-story", OperationsJson.Options),
                        ["workflowVersion"] = JsonSerializer.SerializeToElement(
                            "1.0.0", OperationsJson.Options),
                    }),
            ],
            kit.Identity.ServiceIdentityId);
        var rule = kit.Ops.CreateRule(kit.Org, draft, "user_owner", now);
        kit.Ops.SetRuleStatus(kit.Org, rule.RuleId, true, rule.UpdatedAt, now);
        return kit.Ops.GetRule(kit.Org, rule.RuleId)!;
    }

    private static (
        OperationsOutboxDispatcher Dispatcher,
        WorkflowRunStore Runs,
        FakeRuntime Runtime) CreateDispatcher(TestKit kit, string data)
    {
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var runtime = new FakeRuntime();
        var runs = new WorkflowRunStore(Path.Combine(data, "workflow-runs.db"));
        var service = new WorkflowRunService(
            runs,
            loader,
            runtime,
            leaseDuration: TimeSpan.FromMinutes(1),
            leaseHeartbeat: TimeSpan.FromSeconds(30));
        var runApi = new WorkflowRunApi(
            service, loader, kit.Projects, autoRun: false);
        var starter = new HostRunStarter(
            runApi,
            RepositoryPath("workflows"),
            data,
            kit.Trail,
            kit.Rbac);
        var dispatcher = new OperationsOutboxDispatcher(
            kit.Ops,
            starter,
            new NoopRunLinkReconciler(),
            kit.Trail,
            leaseDuration: TimeSpan.FromSeconds(30),
            initialRetryDelay: TimeSpan.FromMilliseconds(50),
            maxAttempts: 3);
        return (dispatcher, runs, runtime);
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

    private sealed record TestKit(
        ProjectStore Projects,
        RbacService Rbac,
        string Org,
        ServiceIdentityRecord Identity,
        OperationsStore Ops,
        AuditTrail Trail,
        WorkflowRunStore Diagnostics);

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public int Calls { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("ok"),
                },
                []));
        }
    }

    private sealed class NoopRunLinkReconciler : IOperationsRunLinkReconciler
    {
        public RunReconciliationResult ReconcileLinkedRun(
            string organizationId, string runId) => new(0, 0, 0);

        public RunReconciliationResult ReconcileLinkedRuns() => new(0, 0, 0);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-phase4-exit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
