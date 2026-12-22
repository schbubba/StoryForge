using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Organizations;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// P3.4 tests for durable time triggers: scheduling, claims, leases, fencing,
/// catch-up policies, relative references, retries, the host timer loop and
/// the trigger runtime API.
/// </summary>
public sealed class OperationsTimeTriggersTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor ServiceActor = new("service", "svc_automation");

    [Fact]
    public void Schedule_math_handles_interval_weekly_and_dst_rules()
    {
        var interval = new RuleTriggerDefinition("time", IntervalSeconds: 60);
        Assert.Equal(
            BaseTime.AddSeconds(60),
            RuleTimeSchedules.InitialDue(interval, BaseTime));
        Assert.Equal(
            BaseTime.AddSeconds(120),
            RuleTimeSchedules.NextRecurringSlot(interval, BaseTime.AddSeconds(60)));

        var weekly = new RuleTriggerDefinition(
            "time",
            DaysOfWeek: ["mon"],
            LocalTime: "09:00",
            TimeZone: "UTC");
        var sunday = new DateTimeOffset(2026, 6, 7, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(
            new DateTimeOffset(2026, 6, 8, 9, 0, 0, TimeSpan.Zero),
            RuleTimeSchedules.NextWeekly(sunday, weekly, inclusive: true));

        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var springForward = RuleTimeSchedules.ConvertLocalToUtc(
            zone, new DateTime(2026, 3, 8, 2, 30, 0));
        Assert.Equal(
            new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero),
            springForward);
        var fallBack = RuleTimeSchedules.ConvertLocalToUtc(
            zone, new DateTime(2026, 11, 1, 1, 30, 0));
        Assert.Equal(
            new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero),
            fallBack);
        var springWeekly = new RuleTriggerDefinition(
            "time",
            DaysOfWeek: ["sun"],
            LocalTime: "02:30",
            TimeZone: "America/New_York");
        var beforeSpring = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(
            springForward,
            RuleTimeSchedules.NextWeekly(beforeSpring, springWeekly, inclusive: true));

        Assert.Null(RuleTimeSchedules.InitialDue(
            new RuleTriggerDefinition(
                "time", Reference: "work_item.due_at", OffsetSeconds: 60), BaseTime));
    }

    [Fact]
    public void Stale_lease_reclaim_rotates_token_and_old_worker_cannot_commit()
    {
        using var data = new TempDirectory();
        var (ops, _, org, identity, _, _, _) = Setup(data.Path);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var fixedAt = BaseTime.AddSeconds(60);
        var rule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", FixedAt: fixedAt),
            target.WorkItemId, BaseTime, fixedAt);
        var trigger = rule.Trigger;
        Assert.Equal(TriggerStatuses.Scheduled, trigger.Status);
        Assert.Equal(fixedAt, trigger.NextDueAt);

        var first = Assert.Single(ops.ClaimDueTimeTriggers(
            "worker-1", fixedAt.AddSeconds(30), fixedAt));
        var firstToken = first.Run.LeaseToken!;
        Assert.Equal(TriggerStatuses.Due, first.Trigger.Status);
        Assert.True(ops.StartClaimedTimeTrigger(org, trigger.TriggerId, firstToken, fixedAt));
        var request = PriorityActionRequest(target.WorkItemId, "urgent");
        Assert.Null(ops.ApplyRuleRunActions(
            org,
            first.Run.RuleRunId,
            firstToken,
            identity.ServiceIdentityId,
            rule.RuleId,
            rule.Version,
            [request],
            fixedAt.AddSeconds(30)));
        Assert.Equal("normal", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        Assert.Empty(ops.ClaimDueTimeTriggers(
            "worker-2", fixedAt.AddSeconds(60), fixedAt.AddSeconds(5)));

        var second = Assert.Single(ops.ClaimDueTimeTriggers(
            "worker-2", fixedAt.AddSeconds(90), fixedAt.AddSeconds(31)));
        Assert.Equal(first.Run.RuleRunId, second.Run.RuleRunId);
        Assert.NotEqual(firstToken, second.Run.LeaseToken);
        Assert.Equal(2, second.Run.AttemptCount);
        Assert.Equal("worker-2", second.Trigger.ClaimedBy);
        Assert.False(ops.StartClaimedTimeTrigger(
            org, trigger.TriggerId, firstToken, fixedAt.AddSeconds(31)));
        Assert.Null(ops.CompleteRuleRun(
            org, first.Run.RuleRunId, firstToken, RuleRunStatuses.Succeeded,
            "actions_applied", null, null, [], fixedAt.AddSeconds(31)));

        Assert.Null(ops.ApplyRuleRunActions(
            org,
            first.Run.RuleRunId,
            firstToken,
            identity.ServiceIdentityId,
            rule.RuleId,
            rule.Version,
            [request],
            fixedAt.AddSeconds(31)));
        Assert.Equal("normal", ops.GetWorkItem(org, target.WorkItemId)!.Priority);

        Assert.True(ops.StartClaimedTimeTrigger(
            org, trigger.TriggerId, second.Run.LeaseToken!, fixedAt.AddSeconds(31)));
        var applied = ops.ApplyRuleRunActions(
            org,
            first.Run.RuleRunId,
            second.Run.LeaseToken!,
            identity.ServiceIdentityId,
            rule.RuleId,
            rule.Version,
            [request],
            fixedAt.AddSeconds(32));
        Assert.True(applied!.Succeeded);
        var completed = ops.CompleteTimeTriggerSuccess(
            org, trigger.TriggerId, second.Run.LeaseToken!, fixedAt.AddSeconds(32));
        Assert.NotNull(completed);
        Assert.Equal(TriggerStatuses.Succeeded, completed!.Status);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        var fire = ops.GetTriggerFire(org, trigger.TriggerId, fixedAt);
        Assert.NotNull(fire);
        Assert.Equal("succeeded", fire!.Status);
    }

    [Fact]
    public async Task Runner_fires_fixed_time_trigger_once_and_marks_succeeded()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, auditStore, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var fixedAt = BaseTime.AddSeconds(60);
        var rule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", FixedAt: fixedAt),
            target.WorkItemId, BaseTime, fixedAt);
        var disabledRule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", FixedAt: fixedAt),
            target.WorkItemId, BaseTime, fixedAt);
        ops.SetRuleStatus(
            org,
            disabledRule.RuleId,
            false,
            ops.GetRule(org, disabledRule.RuleId)!.UpdatedAt,
            BaseTime.AddSeconds(2));
        Assert.Equal(
            TriggerStatuses.Disabled,
            ops.GetTrigger(org, disabledRule.Trigger.TriggerId)!.Status);
        Assert.Null(ops.GetTrigger(org, disabledRule.Trigger.TriggerId)!.NextDueAt);

        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(59)));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fixedAt));
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(1)));

        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal($"trigger:{rule.Trigger.TriggerId}:{RuleTimeSchedules.Canonical(fixedAt)}",
            run.TriggerOrEventKey);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Succeeded, trigger.Status);
        Assert.Null(trigger.NextDueAt);
        Assert.NotNull(trigger.LastFiredAt);
        Assert.Equal("actions_applied", trigger.LastOutcome);
        var events = QueryBusinessEvents(data.Path, "trigger.fired");
        Assert.Single(events);
        Assert.Contains(
            $"trigger:{rule.Trigger.TriggerId}:{RuleTimeSchedules.Canonical(fixedAt)}:trigger.fired",
            events[0]);
        var auditTypes = auditStore.Query(new AuditQuery(Category: "operations", Limit: 200))
            .Items.Select(item => item.EventType).ToList();
        Assert.Contains("rule.action.executed", auditTypes);
        Assert.Empty(diagnostics.QueryDiagnosticOccurrences(
            new DiagnosticOccurrenceQuery { Limit = 10 }).Items);
        Assert.Empty(ops.ListRuleRuns(org, disabledRule.RuleId));
    }

    [Fact]
    public async Task Recurring_interval_trigger_fires_each_slot_once()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var rule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", IntervalSeconds: 60),
            target.WorkItemId, BaseTime, BaseTime.AddSeconds(1));
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(BaseTime.AddSeconds(61), trigger.NextDueAt);

        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(61)));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(121)));
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(122)));

        var runs = ops.ListRuleRuns(org, rule.RuleId);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, run => Assert.Equal(RuleRunStatuses.Succeeded, run.Status));
        trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, trigger.Status);
        Assert.Equal(BaseTime.AddSeconds(181), trigger.NextDueAt);
        Assert.Equal(2, QueryBusinessEvents(data.Path, "trigger.fired").Count);
        Assert.NotNull(ops.GetTriggerFire(org, trigger.TriggerId, BaseTime.AddSeconds(61)));
        Assert.NotNull(ops.GetTriggerFire(org, trigger.TriggerId, BaseTime.AddSeconds(121)));
    }

    [Fact]
    public async Task Crash_between_claim_and_evaluation_reclaims_same_slot_once()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var fixedAt = BaseTime.AddSeconds(60);
        var rule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", FixedAt: fixedAt),
            target.WorkItemId, BaseTime, fixedAt);
        var claimed = Assert.Single(ops.ClaimDueTimeTriggers(
            "crashed-worker", fixedAt.AddSeconds(30), fixedAt));
        Assert.Equal(RuleRunStatuses.Running, claimed.Run.Status);

        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(31)));
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(32)));

        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal(2, run.AttemptCount);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Succeeded, trigger.Status);
        Assert.Single(QueryBusinessEvents(data.Path, "trigger.fired"));
    }

    [Fact]
    public async Task Catch_up_policies_limit_missed_slots_and_record_skips()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var latestItem = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Latest target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var skipItem = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Skip target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var allItem = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "All target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var trigger = new RuleTriggerDefinition("time", IntervalSeconds: 60);
        var latestRule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId, trigger, latestItem.WorkItemId, BaseTime, BaseTime.AddSeconds(1));
        var skipRule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId, trigger, skipItem.WorkItemId, BaseTime, BaseTime.AddSeconds(1));
        var allRule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId, trigger, allItem.WorkItemId, BaseTime, BaseTime.AddSeconds(1));
        ops.SetTriggerRuntimeSettings(
            org, skipRule.Trigger.TriggerId, new TriggerRuntimeSettingsInput("skip", null, null, null), null, BaseTime.AddSeconds(2));
        ops.SetTriggerRuntimeSettings(
            org, allRule.Trigger.TriggerId, new TriggerRuntimeSettingsInput("all", 2, null, null), null, BaseTime.AddSeconds(2));

        var tickNow = BaseTime.AddSeconds(301);
        Assert.Equal(2, await runner.ProcessTimeTriggersOnceAsync(tickNow));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(tickNow));
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(tickNow));

        var latestRun = Assert.Single(ops.ListRuleRuns(org, latestRule.RuleId));
        Assert.Equal(
            $"trigger:{latestRule.Trigger.TriggerId}:{RuleTimeSchedules.Canonical(BaseTime.AddSeconds(301))}",
            latestRun.TriggerOrEventKey);
        Assert.Equal("urgent", ops.GetWorkItem(org, latestItem.WorkItemId)!.Priority);
        var latest = ops.GetTrigger(org, latestRule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, latest.Status);
        Assert.Equal(BaseTime.AddSeconds(361), latest.NextDueAt);
        Assert.Equal(4, latest.LastSkippedCount);
        Assert.Equal(BaseTime.AddSeconds(61), latest.LastSkippedFirstFor);
        Assert.Equal(BaseTime.AddSeconds(241), latest.LastSkippedLastFor);
        var latestSkip = QueryBusinessEvents(data.Path, "trigger.slot_skipped")
            .Single(item => item.Contains(latestRule.Trigger.TriggerId));
        Assert.Contains("\"policy\":\"latest\"", latestSkip);
        Assert.Contains("\"skippedCount\":4", latestSkip);
        Assert.Contains(RuleTimeSchedules.Canonical(BaseTime.AddSeconds(241)), latestSkip);

        Assert.Empty(ops.ListRuleRuns(org, skipRule.RuleId));
        Assert.Equal("normal", ops.GetWorkItem(org, skipItem.WorkItemId)!.Priority);
        var skip = ops.GetTrigger(org, skipRule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, skip.Status);
        Assert.Equal(BaseTime.AddSeconds(361), skip.NextDueAt);
        Assert.Equal(5, skip.LastSkippedCount);
        Assert.Equal(BaseTime.AddSeconds(301), skip.LastSkippedLastFor);
        var skipEvent = QueryBusinessEvents(data.Path, "trigger.slot_skipped")
            .Single(item => item.Contains(skipRule.Trigger.TriggerId));
        Assert.Contains("\"policy\":\"skip\"", skipEvent);
        Assert.Contains("\"skippedCount\":5", skipEvent);

        var allRuns = ops.ListRuleRuns(org, allRule.RuleId);
        Assert.Equal(2, allRuns.Count);
        Assert.Contains(allRuns, run => run.TriggerOrEventKey.EndsWith(
            RuleTimeSchedules.Canonical(BaseTime.AddSeconds(61)), StringComparison.Ordinal));
        Assert.Contains(allRuns, run => run.TriggerOrEventKey.EndsWith(
            RuleTimeSchedules.Canonical(BaseTime.AddSeconds(121)), StringComparison.Ordinal));
        Assert.Equal("urgent", ops.GetWorkItem(org, allItem.WorkItemId)!.Priority);
        var all = ops.GetTrigger(org, allRule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, all.Status);
        Assert.Equal(BaseTime.AddSeconds(361), all.NextDueAt);
        Assert.Equal(3, all.LastSkippedCount);
        Assert.Equal(BaseTime.AddSeconds(181), all.LastSkippedFirstFor);
        Assert.Equal(BaseTime.AddSeconds(301), all.LastSkippedLastFor);
        var allSkip = QueryBusinessEvents(data.Path, "trigger.slot_skipped")
            .Single(item => item.Contains(allRule.Trigger.TriggerId));
        Assert.Contains("\"policy\":\"all\"", allSkip);
        Assert.Contains("\"skippedCount\":3", allSkip);
    }

    [Fact]
    public async Task Catch_up_skip_skips_a_single_overdue_slot()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Skip target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var rule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", IntervalSeconds: 60),
            target.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(1));
        ops.SetTriggerRuntimeSettings(
            org,
            rule.Trigger.TriggerId,
            new TriggerRuntimeSettingsInput("skip", null, null, null),
            null,
            BaseTime.AddSeconds(2));
        var singleSlot = BaseTime.AddSeconds(61);
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(singleSlot));
        Assert.Empty(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal("normal", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, trigger.Status);
        Assert.Equal(BaseTime.AddSeconds(121), trigger.NextDueAt);
        Assert.Equal(1, trigger.LastSkippedCount);
        Assert.Equal(singleSlot, trigger.LastSkippedFirstFor);
        Assert.Equal(singleSlot, trigger.LastSkippedLastFor);
        var skippedEvent = QueryBusinessEvents(data.Path, "trigger.slot_skipped")
            .Single(item => item.Contains(rule.Trigger.TriggerId));
        Assert.Contains("\"policy\":\"skip\"", skippedEvent);
        Assert.Contains("\"skippedCount\":1", skippedEvent);
        Assert.Contains(RuleTimeSchedules.Canonical(singleSlot), skippedEvent);
    }

    [Fact]
    public async Task Catch_up_latest_handles_more_than_one_thousand_missed_slots()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Latest target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var rule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", IntervalSeconds: 60),
            target.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(1));
        var firstDue = BaseTime.AddSeconds(61);
        var tickNow = firstDue.AddSeconds(60 * 1500);
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(tickNow));
        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(
            $"trigger:{rule.Trigger.TriggerId}:{RuleTimeSchedules.Canonical(tickNow)}",
            run.TriggerOrEventKey);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, trigger.Status);
        Assert.Equal(tickNow.AddSeconds(60), trigger.NextDueAt);
        Assert.Equal(1500, trigger.LastSkippedCount);
        Assert.Equal(firstDue, trigger.LastSkippedFirstFor);
        Assert.Equal(tickNow.AddSeconds(-60), trigger.LastSkippedLastFor);
        var skippedEvent = QueryBusinessEvents(data.Path, "trigger.slot_skipped")
            .Single(item => item.Contains(rule.Trigger.TriggerId));
        Assert.Contains("\"policy\":\"latest\"", skippedEvent);
        Assert.Contains("\"skippedCount\":1500", skippedEvent);
    }

    [Fact]
    public async Task Relative_trigger_fires_at_offset_and_reports_missing_or_changed_reference()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        PublishOperationType(ops, org, BaseTime);
        var dueAt = BaseTime.AddHours(1);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Relative target", null, "normal", null, null, dueAt, null, null),
            ServiceActor,
            BaseTime).Current;
        var relative = new RuleTriggerDefinition(
            "time",
            Reference: "work_item.due_at",
            OffsetSeconds: -600,
            ReferenceId: target.WorkItemId);
        var rule = CreateEnabledTimeRule(
            ops, org, identity.ServiceIdentityId, relative, target.WorkItemId, BaseTime, BaseTime.AddSeconds(1));
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(dueAt.AddSeconds(-600), trigger.NextDueAt);
        Assert.Equal(dueAt, trigger.ScheduledReferenceAt);

        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(dueAt.AddSeconds(-601)));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(dueAt.AddSeconds(-600)));
        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Succeeded, trigger.Status);

        var operation = ops.CreateOperation(
            org,
            "engagement",
            null,
            "Relative commitment operation",
            null,
            "normal",
            null,
            null,
            Json("{}"),
            ServiceActor,
            BaseTime);
        var commitment = ops.CreateCommitment(
            org,
            operation.OperationId,
            "delivery",
            "Deliver",
            BaseTime.AddHours(1),
            null,
            null,
            "UTC",
            null,
            ServiceActor,
            BaseTime.AddSeconds(2))!.Current;
        var commitmentTarget = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Commitment target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var commitmentRule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition(
                "time",
                Reference: "commitment.due_at",
                OffsetSeconds: -300,
                ReferenceId: commitment.CommitmentId),
            commitmentTarget.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(3));
        Assert.Equal(BaseTime.AddHours(1).AddSeconds(-300),
            ops.GetTrigger(org, commitmentRule.Trigger.TriggerId)!.NextDueAt);
                Assert.Equal(1,
            await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddHours(1).AddSeconds(-300)));
        Assert.Equal("urgent", ops.GetWorkItem(org, commitmentTarget.WorkItemId)!.Priority);

        var windowStart = BaseTime.AddHours(2);
        var windowEnd = BaseTime.AddHours(3);
        var windowCommitment = ops.CreateCommitment(
            org,
            operation.OperationId,
            "service",
            "Serve",
            null,
            windowStart,
            windowEnd,
            "UTC",
            null,
            ServiceActor,
            BaseTime.AddSeconds(15))!.Current;
        var windowStartTarget = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Window start target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var windowStartRule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition(
                "time",
                Reference: "commitment.service_window_start",
                OffsetSeconds: 300,
                ReferenceId: windowCommitment.CommitmentId),
            windowStartTarget.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(16));
        Assert.Equal(
            windowStart.AddSeconds(300),
            ops.GetTrigger(org, windowStartRule.Trigger.TriggerId)!.NextDueAt);
        Assert.Equal(
            1,
            await runner.ProcessTimeTriggersOnceAsync(windowStart.AddSeconds(300)));
        Assert.Equal("urgent", ops.GetWorkItem(org, windowStartTarget.WorkItemId)!.Priority);
        Assert.Equal(
            TriggerStatuses.Succeeded,
            ops.GetTrigger(org, windowStartRule.Trigger.TriggerId)!.Status);

        var windowEndTarget = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Window end target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var windowEndRule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition(
                "time",
                Reference: "commitment.service_window_end",
                OffsetSeconds: -600,
                ReferenceId: windowCommitment.CommitmentId),
            windowEndTarget.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(17));
        Assert.Equal(
            windowEnd.AddSeconds(-600),
            ops.GetTrigger(org, windowEndRule.Trigger.TriggerId)!.NextDueAt);
        Assert.Equal(
            1,
            await runner.ProcessTimeTriggersOnceAsync(windowEnd.AddSeconds(-600)));
        Assert.Equal("urgent", ops.GetWorkItem(org, windowEndTarget.WorkItemId)!.Priority);

        var missingTarget = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Missing reference", null, "normal", null, null,
                BaseTime.AddHours(1), null, null),
            ServiceActor,
            BaseTime).Current;
        var missingRule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition(
                "time",
                Reference: "work_item.due_at",
                OffsetSeconds: -600,
                ReferenceId: "wi_missing"),
            missingTarget.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(4));
        var missingTrigger = ops.GetTrigger(org, missingRule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Failed, missingTrigger.Status);
        Assert.Equal("reference.missing", missingTrigger.FailureCode);
        Assert.Null(missingTrigger.NextDueAt);
        Assert.Contains(
            QueryBusinessEvents(data.Path, "trigger.failed"),
            item => item.Contains(missingRule.Trigger.TriggerId));
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddHours(1).AddSeconds(-600)));

        var changedDue = BaseTime.AddHours(2);
        var changedTarget = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Changed reference", null, "normal", null, null, changedDue, null, null),
            ServiceActor,
            BaseTime).Current;
        var changedRule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition(
                "time",
                Reference: "work_item.due_at",
                OffsetSeconds: -600,
                ReferenceId: changedTarget.WorkItemId),
            changedTarget.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(5));
        var fireAt = changedDue.AddSeconds(-600);
        ops.UpdateWorkItem(
            org,
            changedTarget.WorkItemId,
            new WorkItemUpdateInput(null, null, null, null, null, false,
                changedDue.AddHours(1), true, null, null, false),
            null,
            null,
            ServiceActor,
            BaseTime.AddSeconds(10));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fireAt));
        var changedRun = Assert.Single(ops.ListRuleRuns(org, changedRule.RuleId));
        Assert.Equal(RuleRunStatuses.NotMatched, changedRun.Status);
        Assert.Equal("reference_skipped", changedRun.Outcome);
        Assert.Equal("reference.changed", changedRun.FailureCode);
        Assert.Equal("normal", ops.GetWorkItem(org, changedTarget.WorkItemId)!.Priority);
        var changedTrigger = ops.GetTrigger(org, changedRule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Cancelled, changedTrigger.Status);
        Assert.Equal("skipped", changedTrigger.LastOutcome);
        Assert.Equal("reference.changed", changedTrigger.FailureCode);
        Assert.Null(changedRun.ExceptionWorkItemId);
        Assert.Null(changedTrigger.NextDueAt);
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(fireAt));
        Assert.Single(ops.ListRuleRuns(org, changedRule.RuleId));

        var laterDue = BaseTime.AddHours(4);
        var missingLaterTarget = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Missing later target", null, "normal", null, null, laterDue, null, null),
            ServiceActor,
            BaseTime).Current;
        var missingLaterRule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition(
                "time",
                Reference: "work_item.due_at",
                OffsetSeconds: -600,
                ReferenceId: missingLaterTarget.WorkItemId),
            missingLaterTarget.WorkItemId,
            BaseTime,
            BaseTime.AddSeconds(20));
        var missingLaterFireAt = laterDue.AddSeconds(-600);
        Assert.Equal(
            missingLaterFireAt,
            ops.GetTrigger(org, missingLaterRule.Trigger.TriggerId)!.NextDueAt);
        ops.UpdateWorkItem(
            org,
            missingLaterTarget.WorkItemId,
            new WorkItemUpdateInput(null, null, null, null, null, false, null, true, null, null, false),
            null,
            null,
            ServiceActor,
            BaseTime.AddSeconds(21));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(missingLaterFireAt));
        var missingLaterRun = Assert.Single(ops.ListRuleRuns(org, missingLaterRule.RuleId));
        Assert.Equal(RuleRunStatuses.NotMatched, missingLaterRun.Status);
        Assert.Equal("reference_skipped", missingLaterRun.Outcome);
        Assert.Equal("reference.missing", missingLaterRun.FailureCode);
        Assert.Null(missingLaterRun.ExceptionWorkItemId);
        var missingLaterTrigger = ops.GetTrigger(org, missingLaterRule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Cancelled, missingLaterTrigger.Status);
        Assert.Equal("skipped", missingLaterTrigger.LastOutcome);
        Assert.Equal("reference.missing", missingLaterTrigger.FailureCode);
        Assert.Equal("normal", ops.GetWorkItem(org, missingLaterTarget.WorkItemId)!.Priority);
    }

    [Fact]
    public async Task Failure_marks_trigger_and_run_failed_retries_bounded_and_manual_retry()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, auditStore, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var fixedAt = BaseTime.AddSeconds(60);
        var rule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", FixedAt: fixedAt),
            "wi_missing",
            BaseTime,
            fixedAt);

        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fixedAt));
        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, run.Status);
        Assert.Equal("action.failed", run.FailureCode);
        Assert.NotNull(run.ExceptionWorkItemId);
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Failed, trigger.Status);
        Assert.Equal(1, trigger.AttemptCount);
        Assert.Equal("action.failed", trigger.FailureCode);
        Assert.Equal(fixedAt.AddSeconds(5), trigger.NextDueAt);
        var exceptionId = run.ExceptionWorkItemId;

        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(4)));
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(5)));
        trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(2, trigger.AttemptCount);
        Assert.Equal(fixedAt.AddSeconds(15), trigger.NextDueAt);
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(15)));
        trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(3, trigger.AttemptCount);
        Assert.Null(trigger.NextDueAt);
        Assert.Equal(TriggerStatuses.Failed, trigger.Status);
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(16)));

        var finalRun = ops.GetRuleRun(org, run.RuleRunId)!;
        Assert.Equal(RuleRunStatuses.Failed, finalRun.Status);
        Assert.Equal(3, finalRun.AttemptCount);
        Assert.Equal(exceptionId, finalRun.ExceptionWorkItemId);
        Assert.Single(ops.ListWorkItems(org, new WorkItemFilter()), item => item.Kind == "exception");
        Assert.Single(QueryBusinessEvents(data.Path, "trigger.failed"));
        Assert.Contains(
            auditStore.Query(new AuditQuery(Category: "operations", Limit: 200)).Items,
            item => item.EventType == "rule.run.failed");
        Assert.Contains(
            diagnostics.QueryDiagnosticOccurrences(
                new DiagnosticOccurrenceQuery { Limit = 20 }).Items,
            item => item.Code == "rule.run.failed");

        var manualNow = fixedAt.AddSeconds(100);
        var retried = ops.RetryTimeTrigger(org, rule.Trigger.TriggerId, manualNow);
        Assert.NotNull(retried);
        Assert.Equal(manualNow, retried!.NextDueAt);
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(manualNow));
        trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(4, trigger.AttemptCount);
        Assert.Null(trigger.NextDueAt);
        Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Single(ops.ListWorkItems(org, new WorkItemFilter()), item => item.Kind == "exception");
    }

    [Fact]
    public async Task Time_trigger_workflow_request_creates_one_outbox_request_under_retry_and_restart()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var project = new ProjectStore(Path.Combine(data.Path, "runs.db"))
            .CreateInOrganization("Timer project", null, null, "user_owner", org);
        var fixedAt = BaseTime.AddSeconds(60);
        var rule = CreateEnabledWorkflowRule(
            ops, org, identity.ServiceIdentityId, project.ProjectId, fixedAt, BaseTime, fixedAt);

        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(fixedAt));
        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        var firstRequests = QueryOutbox(data.Path, org, run.RuleRunId);
        Assert.Single(firstRequests);
        Assert.Contains($"rule:{run.RuleRunId}:0", firstRequests[0]);
        Assert.Contains(project.ProjectId, firstRequests[0]);
        Assert.Contains("example-story", firstRequests[0]);

        var restarted = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        Assert.Equal(0, await restarted.ProcessTimeTriggersOnceAsync(fixedAt.AddSeconds(1)));
        Assert.Single(QueryOutbox(data.Path, org, run.RuleRunId));
        Assert.Single(ops.ListRuleRuns(org, rule.RuleId));

        var crashAt = fixedAt.AddSeconds(10);
        var crashRule = CreateEnabledWorkflowRule(
            ops, org, identity.ServiceIdentityId, project.ProjectId,
            crashAt, BaseTime.AddSeconds(2), crashAt);
        var claimed = Assert.Single(ops.ClaimDueTimeTriggers(
            "crashed-worker", crashAt.AddSeconds(30), crashAt));
        Assert.True(ops.StartClaimedTimeTrigger(
            org, crashRule.Trigger.TriggerId, claimed.Run.LeaseToken!, crashAt));
        var request = new RuleRunActionRequest(
            0,
            "workflow.run.request",
            JsonSerializer.SerializeToElement(
                new Dictionary<string, object?> { ["projectId"] = project.ProjectId },
                OperationsJson.Options),
            JsonSerializer.SerializeToElement(
                new Dictionary<string, object?>
                {
                    ["workflowId"] = "example-story",
                    ["workflowVersion"] = "1.0.0",
                },
                OperationsJson.Options),
            JsonSerializer.SerializeToElement(
                new Dictionary<string, object?>(), OperationsJson.Options));
        var applied = ops.ApplyRuleRunActions(
            org,
            claimed.Run.RuleRunId,
            claimed.Run.LeaseToken!,
            identity.ServiceIdentityId,
            crashRule.RuleId,
            crashRule.Version,
            [request],
            crashAt.AddSeconds(1));
        Assert.True(applied!.Succeeded);
        Assert.Single(QueryOutbox(data.Path, org, claimed.Run.RuleRunId));

        Assert.Equal(0, await restarted.ProcessTimeTriggersOnceAsync(crashAt.AddSeconds(31)));
        Assert.Equal(
            TriggerStatuses.Succeeded,
            ops.GetTrigger(org, crashRule.Trigger.TriggerId)!.Status);
        Assert.Single(QueryOutbox(data.Path, org, claimed.Run.RuleRunId));
        Assert.Single(ops.ListRuleRuns(org, crashRule.RuleId));
    }

    [Fact]
    public async Task Timer_loop_starts_on_run_and_polls_until_cancelled()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, _, diagnostics, trail) = Setup(data.Path);
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);
        var now = DateTimeOffset.UtcNow;
        ops.SetAutomationIdentityDesignation(org, identity.ServiceIdentityId, "user_owner", now);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Loop target", null, "normal", null, null, null, null, null),
            ServiceActor,
            now).Current;
        var rule = CreateEnabledTimeRule(
            ops,
            org,
            identity.ServiceIdentityId,
            new RuleTriggerDefinition("time", FixedAt: now.UtcDateTime.AddSeconds(-5)),
            target.WorkItemId,
            now,
            now.AddMilliseconds(10));
        var loop = new OperationsTimerLoop(runner, TimeSpan.FromMilliseconds(20));
        using var cancellation = new CancellationTokenSource();
        var loopTask = loop.RunLoopAsync(cancellation.Token);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (string.Equals(
                    ops.GetTrigger(org, rule.Trigger.TriggerId)!.Status,
                    TriggerStatuses.Succeeded,
                    StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(20);
        }

        cancellation.Cancel();
        await loopTask;
        var trigger = ops.GetTrigger(org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Succeeded, trigger.Status);
        Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);

        Assert.Equal(15, OperationsTimerLoop.ResolveInterval(null).TotalSeconds);
        Assert.Equal(5, OperationsTimerLoop.ResolveInterval("1").TotalSeconds);
        Assert.Equal(60, OperationsTimerLoop.ResolveInterval("999").TotalSeconds);
        Assert.Equal(15, OperationsTimerLoop.ResolveInterval("bad").TotalSeconds);
    }

    [Fact]
    public async Task Api_updates_trigger_runtime_settings_audits_and_retry_is_guarded()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();
        var org = OrganizationIds.LocalOrganization;

        string serviceId;
        using (var service = await client.PostAsJsonAsync(
                   $"/api/organizations/{org}/service-identities",
                   new { name = "timer-automation", roles = new[] { "manager" }, scopes = new[] { "read" } }))
        {
            Assert.Equal(HttpStatusCode.Created, service.StatusCode);
            using var body = JsonDocument.Parse(await service.Content.ReadAsStringAsync());
            serviceId = body.RootElement.GetProperty("serviceIdentityId").GetString()!;
        }

        using (var designate = await SendAsync(
                   client, HttpMethod.Put, "/api/operations/automation-identity",
                   new { serviceIdentityId = serviceId }, "timer-designate"))
        {
            Assert.Equal(HttpStatusCode.OK, designate.StatusCode);
        }

        var fixedAt = DateTimeOffset.UtcNow.AddHours(1);
        var draft = EmitApiDraft(
            serviceId,
            new Dictionary<string, object?>
            {
                ["kind"] = "time",
                ["fixedAt"] = RuleTimeSchedules.Canonical(fixedAt),
            });
        string ruleId;
        string ruleEtag;
        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules", draft, "timer-rule-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            ruleEtag = create.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            ruleId = body.RootElement.GetProperty("ruleId").GetString()!;
        }

        using (var enable = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/enable",
                   new { }, "timer-rule-enable", ifMatch: ruleEtag))
        {
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        }

        string triggerId;
        string triggerEtag;
        using (var trigger = await client.GetAsync($"/api/operations/rules/{ruleId}"))
        {
            using var body = JsonDocument.Parse(await trigger.Content.ReadAsStringAsync());
            triggerId = body.RootElement
                .GetProperty("trigger").GetProperty("triggerId").GetString()!;
        }

        using (var read = await client.GetAsync($"/api/operations/triggers/{triggerId}"))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            triggerEtag = read.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
            Assert.Equal("scheduled", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(fixedAt, body.RootElement.GetProperty("nextDueAt").GetDateTimeOffset());
            Assert.Equal("latest", body.RootElement.GetProperty("catchUpPolicy").GetString());
            Assert.Equal(5, body.RootElement.GetProperty("catchUpLimit").GetInt32());
            Assert.Equal(3, body.RootElement.GetProperty("retryMaxAttempts").GetInt32());
            Assert.False(body.RootElement.TryGetProperty("leaseToken", out _));
        }

        using (var patch = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/operations/triggers/{triggerId}",
                   new
                   {
                       catchUpPolicy = "all",
                       catchUpLimit = 3,
                       retryMaxAttempts = 4,
                       retryBaseSeconds = 7,
                   },
                   "timer-trigger-patch",
                   ifMatch: triggerEtag))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
            using var body = JsonDocument.Parse(await patch.Content.ReadAsStringAsync());
            Assert.Equal("all", body.RootElement.GetProperty("catchUpPolicy").GetString());
            Assert.Equal(3, body.RootElement.GetProperty("catchUpLimit").GetInt32());
            Assert.Equal(4, body.RootElement.GetProperty("retryMaxAttempts").GetInt32());
            Assert.Equal(7, body.RootElement.GetProperty("retryBaseSeconds").GetInt32());
        }

        using (var invalid = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/operations/triggers/{triggerId}",
                   new { catchUpLimit = 0 },
                   "timer-trigger-invalid"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Contains(
                "operations.trigger-invalid",
                await invalid.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var unknown = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/operations/triggers/{triggerId}",
                   new { schedule = "every minute" },
                   "timer-trigger-unknown"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        }

        using (var retry = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/operations/triggers/{triggerId}/retry",
                   new { },
                   "timer-trigger-retry-guard"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, retry.StatusCode);
            Assert.Contains(
                "operations.trigger-not-retryable",
                await retry.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var audit = await client.GetAsync(
                   "/api/audit/events?eventType=trigger.changed&limit=50"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            var metadata = item.GetProperty("metadata");
            Assert.Equal("time", metadata.GetProperty("triggerKind").GetString());
            var changed = metadata.GetProperty("changedFields").EnumerateArray()
                .Select(value => value.GetString()).ToList();
            Assert.Contains("catchUpPolicy", changed);
            Assert.Contains("catchUpLimit", changed);
            Assert.Contains("retryMaxAttempts", changed);
            Assert.Contains("retryBaseSeconds", changed);
        }
    }

    [Fact]
    public void P34_routes_are_human_only_and_use_rule_permissions()
    {
        foreach (var (method, pattern, permission) in new[]
                 {
                     ("PATCH", "/api/operations/triggers/{triggerId}",
                         RbacPermissions.OperationsRulesManage),
                     ("POST", "/api/operations/triggers/{triggerId}/retry",
                         RbacPermissions.OperationsRulesManage),
                 })
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement));
            Assert.Equal(permission, requirement.Permission);
            Assert.True(requirement.HumanOnly);
            Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);
        }
    }

    private static RuleRecord CreateEnabledWorkflowRule(
        OperationsStore ops,
        string organizationId,
        string identityId,
        string projectId,
        DateTimeOffset fixedAt,
        DateTimeOffset createdNow,
        DateTimeOffset enableNow)
    {
        var draft = new RuleDraft(
            "Workflow time rule",
            null,
            new RuleTriggerDefinition("time", FixedAt: fixedAt),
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
            identityId);
        var rule = ops.CreateRule(organizationId, draft, "user_owner", createdNow);
        ops.SetRuleStatus(organizationId, rule.RuleId, true, rule.UpdatedAt, enableNow);
        return ops.GetRule(organizationId, rule.RuleId)!;
    }

    private static List<string> QueryOutbox(string data, string organizationId, string ruleRunId)
    {
        var items = new List<string>();
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "operations.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT request_key || '|' || project_id || '|' || workflow_id
            FROM operations_outbox
            WHERE organization_id = $organization AND source_id = $run
            ORDER BY created_at, outbox_id;
            """;
        command.Parameters.AddWithValue("$organization", organizationId);
        command.Parameters.AddWithValue("$run", ruleRunId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(reader.GetString(0));
        }

        return items;
    }

    private static RuleRecord CreateEnabledTimeRule(
        OperationsStore ops,
        string organizationId,
        string identityId,
        RuleTriggerDefinition trigger,
        string workItemId,
        DateTimeOffset createdNow,
        DateTimeOffset enableNow,
        string priority = "urgent")
    {
        var draft = new RuleDraft(
            "Time rule",
            null,
            trigger,
            [],
            [
                new RuleActionDefinition(
                    "work_item.set_priority",
                    new Dictionary<string, JsonElement>
                    {
                        ["workItemId"] = JsonSerializer.SerializeToElement(
                            workItemId, OperationsJson.Options),
                    },
                    new Dictionary<string, JsonElement>
                    {
                        ["priority"] = JsonSerializer.SerializeToElement(
                            priority, OperationsJson.Options),
                    }),
            ],
            identityId);
        var rule = ops.CreateRule(organizationId, draft, "user_owner", createdNow);
        ops.SetRuleStatus(organizationId, rule.RuleId, true, rule.UpdatedAt, enableNow);
        return ops.GetRule(organizationId, rule.RuleId)!;
    }

    private static RuleRunActionRequest PriorityActionRequest(string workItemId, string priority) =>
        new(
            0,
            "work_item.set_priority",
            JsonSerializer.SerializeToElement(
                new Dictionary<string, object?> { ["workItemId"] = workItemId },
                OperationsJson.Options),
            JsonSerializer.SerializeToElement(
                new Dictionary<string, object?> { ["priority"] = priority },
                OperationsJson.Options),
            JsonSerializer.SerializeToElement(
                new Dictionary<string, object?>(), OperationsJson.Options));

    private static Dictionary<string, object?> EmitApiDraft(
        string identity,
        Dictionary<string, object?>? trigger = null) => new()
    {
        ["name"] = "Timer notify",
        ["description"] = "Emit a notification from a timer",
        ["trigger"] = trigger ?? new Dictionary<string, object?>
        {
            ["kind"] = "event",
            ["eventType"] = "work_item.created",
            ["source"] = "internal",
        },
        ["conditions"] = new List<object>(),
        ["actions"] = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["kind"] = "event.emit",
                ["target"] = new Dictionary<string, object?>(),
                ["fields"] = new Dictionary<string, object?>
                {
                    ["type"] = "notification.requested",
                    ["subjectType"] = "work_item",
                    ["subjectId"] = new Dictionary<string, string>
                    {
                        ["path"] = "event.subject.id",
                    },
                    ["conditionKey"] = "timer_fired",
                    ["attentionType"] = "review",
                    ["severity"] = "normal",
                },
            },
        },
        ["automationIdentityId"] = identity,
    };

    private static (
        OperationsStore Ops,
        RbacService Rbac,
        string Org,
        ServiceIdentityRecord Identity,
        AuditStore Audit,
        WorkflowRunStore Diagnostics,
        AuditTrail Trail) Setup(string data)
    {
        var security = new SecurityStore(Path.Combine(data, "app.db"));
        var projects = new ProjectStore(Path.Combine(data, "runs.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization("Timer org", null, "user_owner");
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
        var audit = new AuditStore(Path.Combine(data, "audit.db"));
        var trail = new AuditTrail(new AuditService(audit), data);
        var diagnostics = new WorkflowRunStore(Path.Combine(data, "run-diagnostics.db"));
        return (ops, rbac, organization.OrganizationId, identity, audit, diagnostics, trail);
    }

    private static void PublishOperationType(
        OperationsStore store,
        string organizationId,
        DateTimeOffset now)
    {
        var draft = new OperationTypeDefinitionDraft(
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
        var type = store.CreateOperationTypeDraft(organizationId, draft, now);
        store.PublishOperationType(organizationId, draft.TypeKey, type.Version, now);
    }

    private static List<string> QueryBusinessEvents(string data, string eventType)
    {
        var items = new List<string>();
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "operations.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT event_key || '|' || payload_json
            FROM business_events
            WHERE event_type = $type
            ORDER BY sequence;
            """;
        command.Parameters.AddWithValue("$type", eventType);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(reader.GetString(0));
        }

        return items;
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
        object body,
        string idempotencyKey,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        request.Content = new StringContent(
            JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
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
                "storyforge-operations-time-triggers-" + Guid.NewGuid().ToString("N"));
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
