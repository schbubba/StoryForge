using System.Net;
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
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Organizations;
using StoryForge.Core.Workflows;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Phase 3 exit proof. Uses the existing fake runtime and SQLite stores to
/// prove idempotent event and time rule runs through the outbox, restart and
/// replay safety, stored catch-up policy, visible and diagnosable failures,
/// least-privilege automation identities, cross-organization denial and safe
/// audit metadata.
/// </summary>
public sealed class OperationsPhase3ExitProofTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");
    private static readonly OperationsActor ServiceActor = new("service", "svc_automation");
    private const string WorkflowId = "example-story";
    private const string WorkflowVersion = "1.0.0";

    [Fact]
    public async Task Phase3_event_rule_starts_one_run_through_outbox_and_survives_ticks_restart_and_replay()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var now = DateTimeOffset.UtcNow;
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);
        var project = kit.Projects.CreateInOrganization(
            "Event exit project", null, null, "user_owner", kit.Org);
        var rule = CreateEnabledWorkflowRule(
            kit.Ops,
            kit.Org,
            kit.Identity.ServiceIdentityId,
            project.ProjectId,
            new RuleTriggerDefinition(
                "event", EventType: "work_item.created", Source: "internal"),
            now,
            now.AddSeconds(1),
            "Event workflow rule");

        const string marker = "SENSITIVE-work-item-title-marker";
        kit.Ops.CreateWorkItem(
            kit.Org,
            new WorkItemCreateInput(
                "task", marker, null, "normal", null, null, null, null, null),
            Owner,
            now.AddSeconds(2));

        var runner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal("actions_applied", run.Outcome);
        var action = Assert.Single(run.Actions);
        Assert.Equal("workflow.run.request", action.ActionKind);
        Assert.Equal("succeeded", action.Status);
        Assert.Contains("outboxId", action.ResultJson, StringComparison.Ordinal);

        // Duplicate ticks, a fresh runner and replayed event enqueue work must
        // not create a second rule run or another outbox request.
        Assert.Equal(0, kit.Ops.EnqueueEventRuleRuns(now.AddSeconds(3)));
        Assert.Equal(0, await runner.ProcessOnceAsync());
        var restartedRunner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(0, await restartedRunner.ProcessOnceAsync());
        Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Single(QueryOutbox(data.Path, kit.Org, run.RuleRunId));

        var (dispatcher, workflowRuns, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
        var (restartedDispatcher, _, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(0, await restartedDispatcher.DispatchOnceAsync());

        var workflowRun = Assert.Single(
            workflowRuns.ListRuns(50, 0, project.ProjectId));
        Assert.Equal($"rule:{run.RuleRunId}:0", workflowRun.RequestKey);
        Assert.Equal(kit.Org, workflowRun.OrganizationId);
        Assert.Equal(
            kit.Identity.ServiceIdentityId,
            workflowRun.ExecutingServiceIdentityId);
        var outbox = Assert.Single(QueryOutbox(data.Path, kit.Org, run.RuleRunId));
        Assert.Equal("dispatched", outbox.Status);
        Assert.Equal(workflowRun.RunId, outbox.RunId);
        Assert.Equal($"rule:{run.RuleRunId}:0", outbox.RequestKey);

        // Execution audit uses the automation identity, not the rule editor,
        // and carries only safe identifiers and codes.
        var executed = Assert.Single(
            kit.Audit.Query(new AuditQuery(
                    EventType: "rule.action.executed", Limit: 50))
                .Items);
        Assert.Equal(kit.Identity.ServiceIdentityId, executed.Actor.Id);
        Assert.Equal("service", executed.Actor.Type);
        AssertMetadataOnlySafe(
            executed.Metadata,
            ["organizationId", "ruleId", "version", "ruleRunId", "actionKind",
                "outcome", "operationId", "workItemId", "projectId", "outboxId",
                "targetType", "targetId"],
            marker);
        Assert.Equal(marker, kit.Ops.ListWorkItems(kit.Org, new WorkItemFilter())
            .Single(item => item.Kind == "task").Title);
    }

    [Fact]
    public async Task Phase3_time_rule_missed_slots_follow_policy_and_restart_reuses_the_same_run()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var baseTime = new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", baseTime);
        var project = kit.Projects.CreateInOrganization(
            "Timer exit project", null, null, "user_owner", kit.Org);
        var rule = CreateEnabledWorkflowRule(
            kit.Ops,
            kit.Org,
            kit.Identity.ServiceIdentityId,
            project.ProjectId,
            new RuleTriggerDefinition("time", IntervalSeconds: 60),
            baseTime,
            baseTime.AddSeconds(1),
            "Time workflow rule");
        var firstDue = baseTime.AddSeconds(61);

        // Five slots are overdue: 61, 121, 181, 241 and 301. The default
        // latest policy evaluates only 301, skips four and schedules 361.
        var tickNow = baseTime.AddSeconds(310);
        var runner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(tickNow));
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        var trigger = kit.Ops.GetTrigger(kit.Org, rule.Trigger.TriggerId)!;
        Assert.Equal(TriggerStatuses.Scheduled, trigger.Status);
        Assert.Equal(baseTime.AddSeconds(361), trigger.NextDueAt);
        Assert.Equal(4, trigger.LastSkippedCount);
        Assert.Equal(firstDue, trigger.LastSkippedFirstFor);
        Assert.Equal(baseTime.AddSeconds(241), trigger.LastSkippedLastFor);
        var skipped = Assert.Single(kit.Ops.ListBusinessEvents(
            kit.Org, eventType: "trigger.slot_skipped"));
        using (var payload = JsonDocument.Parse(skipped.PayloadJson))
        {
            Assert.Equal("latest", payload.RootElement.GetProperty("policy").GetString());
            Assert.Equal(4, payload.RootElement.GetProperty("skippedCount").GetInt32());
            Assert.Equal(
                firstDue,
                payload.RootElement.GetProperty("firstSkippedFor").GetDateTimeOffset());
            Assert.Equal(
                baseTime.AddSeconds(241),
                payload.RootElement.GetProperty("lastSkippedFor").GetDateTimeOffset());
        }

        // Replaying the same time tick and restarting the runner create no
        // second rule run; dispatching the outbox repeatedly creates one run.
        Assert.Equal(0, await runner.ProcessTimeTriggersOnceAsync(tickNow));
        var restartedRunner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(0, await restartedRunner.ProcessTimeTriggersOnceAsync(tickNow));
        Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Single(QueryOutbox(data.Path, kit.Org, run.RuleRunId));

        var (dispatcher, workflowRuns, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
        var (restartedDispatcher, _, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(0, await restartedDispatcher.DispatchOnceAsync());
        Assert.Single(workflowRuns.ListRuns(50, 0, project.ProjectId));
        var outbox = Assert.Single(QueryOutbox(data.Path, kit.Org, run.RuleRunId));
        Assert.Equal("dispatched", outbox.Status);
        Assert.Equal($"rule:{run.RuleRunId}:0", outbox.RequestKey);
    }

    [Fact]
    public async Task Phase3_failed_action_creates_diagnostic_exception_and_visible_state()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var now = DateTimeOffset.UtcNow;
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);
        var rule = CreateEnabledPriorityRule(
            kit.Ops,
            kit.Org,
            kit.Identity.ServiceIdentityId,
            "wi_missing",
            now,
            now.AddSeconds(1),
            "Failing rule");
        const string marker = "SENSITIVE-failure-title-marker";
        kit.Ops.CreateWorkItem(
            kit.Org,
            new WorkItemCreateInput(
                "task", marker, null, "normal", null, null, null, null, null),
            Owner,
            now.AddSeconds(2));

        var runner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, run.Status);
        Assert.Equal("action.failed", run.FailureCode);
        Assert.Equal("failed", run.Outcome);
        Assert.NotNull(run.ExceptionWorkItemId);
        var failedAction = Assert.Single(run.Actions);
        Assert.Equal("work_item.set_priority", failedAction.ActionKind);
        Assert.Equal("failed", failedAction.Status);
        Assert.NotNull(failedAction.ResultCode);

        var exception = kit.Ops.GetWorkItem(kit.Org, run.ExceptionWorkItemId!);
        Assert.NotNull(exception);
        Assert.Equal("exception", exception!.Kind);
        Assert.Contains(run.RuleRunId, exception.Title, StringComparison.Ordinal);
        Assert.Contains("action.failed", exception.Description, StringComparison.Ordinal);
        Assert.DoesNotContain(marker, exception.Title + exception.Description);
        Assert.Single(
            kit.Ops.ListWorkItems(kit.Org, new WorkItemFilter()),
            item => item.Kind == "exception");

        var occurrence = Assert.Single(
            kit.Diagnostics.QueryDiagnosticOccurrences(
                new DiagnosticOccurrenceQuery { Limit = 20 }).Items,
            item => item.Code == "rule.run.failed");
        Assert.Equal(run.RuleRunId, occurrence.TraceId);
        Assert.True(occurrence.Retryable);
        Assert.Equal("rule.run", occurrence.Operation);

        var failedAudit = Assert.Single(
            kit.Audit.Query(new AuditQuery(
                    EventType: "rule.run.failed", Limit: 50))
                .Items);
        Assert.Equal(kit.Identity.ServiceIdentityId, failedAudit.Actor.Name);
        Assert.Equal("service", failedAudit.Actor.Type);
        Assert.Equal(
            "action.failed",
            failedAudit.Metadata.GetProperty("reasonCode").GetString());
        AssertMetadataOnlySafe(
            failedAudit.Metadata,
            ["organizationId", "ruleId", "version", "ruleRunId", "reasonCode",
                "triggerId", "eventId", "actionKind", "operationId"],
            marker);

        // The failure is visible in the failures view source; malformed or
        // missing targets stay diagnosable without creating outbox work.
        Assert.Contains(
            kit.Ops.ListRuleRuns(kit.Org, status: RuleRunStatuses.Failed),
            item => item.RuleRunId == run.RuleRunId);
        Assert.Empty(kit.Ops.ListFailedOutboxRequests(kit.Org));
    }

    [Fact]
    public async Task Phase3_denied_action_retries_the_same_run_and_never_exceeds_the_identity()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var now = DateTimeOffset.UtcNow;
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);
        var target = kit.Ops.CreateWorkItem(
            kit.Org,
            new WorkItemCreateInput(
                "task", "Priority target", null, "normal", null, null, null, null, null),
            ServiceActor,
            now);
        Assert.Equal(0, kit.Ops.EnqueueEventRuleRuns(now));
        var rule = CreateEnabledPriorityRule(
            kit.Ops,
            kit.Org,
            kit.Identity.ServiceIdentityId,
            target.Current.WorkItemId,
            now,
            now.AddSeconds(1),
            "Denied rule");
        kit.Rbac.Store.SetServiceIdentityRoles(
            kit.Org, kit.Identity.ServiceIdentityId, [RbacRoles.Viewer], "user_owner");
        kit.Ops.CreateWorkItem(
            kit.Org,
            new WorkItemCreateInput(
                "task", "Trigger denied rule", null, "normal", null, null, null, null, null),
            Owner,
            now.AddSeconds(2));

        var runner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var deniedRun = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, deniedRun.Status);
        Assert.Equal("action.denied", deniedRun.FailureCode);
        var deniedAction = Assert.Single(deniedRun.Actions);
        Assert.Equal("denied", deniedAction.Status);
        Assert.Equal("permission.denied", deniedAction.ResultCode);
        Assert.Equal("normal", kit.Ops.GetWorkItem(kit.Org, target.Current.WorkItemId)!.Priority);
        Assert.NotNull(deniedRun.ExceptionWorkItemId);
        Assert.Single(
            kit.Ops.ListWorkItems(kit.Org, new WorkItemFilter()),
            item => item.Kind == "exception");
        Assert.Contains(
            kit.Diagnostics.QueryDiagnosticOccurrences(
                    new DiagnosticOccurrenceQuery { Limit = 20 }).Items,
            item => item.Code == "rule.run.failed");
        var deniedAudit = kit.Audit.Query(new AuditQuery(
                EventType: "rule.action.denied", Limit: 50))
            .Items;
        Assert.Single(deniedAudit);
        Assert.DoesNotContain(
            kit.Audit.Query(new AuditQuery(
                    EventType: "rule.action.executed", Limit: 50))
                .Items,
            item => item.Target?.Id == deniedRun.RuleRunId);
        AssertMetadataOnlySafe(
            deniedAudit[0].Metadata,
            ["organizationId", "ruleId", "version", "ruleRunId", "actionKind",
                "reasonCode", "operationId", "workItemId", "projectId",
                "targetType", "targetId"],
            "Priority target");

        // Fixing the identity permission and retrying is safe: the same rule
        // run id is reused, the action succeeds once and no second exception
        // item or diagnostic side effect is created.
        Assert.Empty(QueryOutbox(data.Path, kit.Org, deniedRun.RuleRunId));
        kit.Rbac.Store.SetServiceIdentityRoles(
            kit.Org, kit.Identity.ServiceIdentityId, [RbacRoles.Manager], "user_owner");
        var retried = kit.Ops.RetryRuleRun(
            kit.Org, deniedRun.RuleRunId, DateTimeOffset.UtcNow);
        Assert.NotNull(retried);
        Assert.Equal(RuleRunStatuses.Pending, retried!.Status);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var succeeded = kit.Ops.GetRuleRun(kit.Org, deniedRun.RuleRunId)!;
        Assert.Equal(RuleRunStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.AttemptCount);
        Assert.Equal(deniedRun.ExceptionWorkItemId, succeeded.ExceptionWorkItemId);
        Assert.Equal(
            "urgent", kit.Ops.GetWorkItem(kit.Org, target.Current.WorkItemId)!.Priority);
        Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Single(
            kit.Ops.ListWorkItems(kit.Org, new WorkItemFilter()),
            item => item.Kind == "exception");
        Assert.NotNull(QueryOutbox(data.Path, kit.Org, deniedRun.RuleRunId));
    }

    [Fact]
    public async Task Phase3_rules_cannot_approve_or_manage_and_cross_org_requests_are_denied_safely()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var now = DateTimeOffset.UtcNow;
        var otherOrg = kit.Security.CreateOrganization(
            "Other organization", null, "user_owner").OrganizationId;
        var otherProject = kit.Projects.CreateInOrganization(
            "Other project", null, null, "user_owner", otherOrg);
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);

        // Automation identity designation rejects roles and scopes above the
        // least-privilege automation boundary.
        var ownerIdentity = kit.Security.CreateServiceIdentity(
            kit.Org, "owner-automation", null, [RbacRoles.Owner], "user_owner",
            "tok_owner_" + Guid.NewGuid().ToString("N"), "sf_test",
            "hash_owner_" + Guid.NewGuid().ToString("N"), ["read"], null);
        Assert.Equal(
            "identity.role",
            RuleAutomationPolicy.ValidateIdentityForDesignation(
                kit.Rbac, kit.Org, ownerIdentity.ServiceIdentityId));
        var approveIdentity = kit.Security.CreateServiceIdentity(
            kit.Org, "approve-automation", null, [RbacRoles.Manager], "user_owner",
            "tok_approve_" + Guid.NewGuid().ToString("N"), "sf_test",
            "hash_approve_" + Guid.NewGuid().ToString("N"), ["read", "approve"], null);
        Assert.Equal(
            "identity.scope",
            RuleAutomationPolicy.ValidateIdentityForDesignation(
                kit.Rbac, kit.Org, approveIdentity.ServiceIdentityId));

        // The closed action catalogue and the execution policy reject approval,
        // decision, rule management and definition management actions.
        var forbiddenActions = new[]
        {
            "approval.approve",
            "approval.review",
            "decision.record",
            "work_item.decision.record",
            "rule.manage",
            "definition.manage",
        };
        foreach (var forbidden in forbiddenActions)
        {
            Assert.DoesNotContain(forbidden, RuleCatalogue.ActionKinds);
            Assert.False(RuleAutomationPolicy.CanPerformAction(
                kit.Rbac,
                new RbacPrincipal(
                    RbacPrincipal.ServiceType,
                    kit.Identity.ServiceIdentityId,
                    null,
                    kit.Org),
                kit.Org,
                forbidden,
                null,
                out var reason));
            Assert.Equal("action.unknown", reason);
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            kit.Identity.ServiceIdentityId,
            null,
            kit.Org);
        Assert.False(kit.Rbac.HasAnyPermission(
            principal, RbacPermissions.OperationsRulesManage));
        Assert.False(kit.Rbac.HasAnyPermission(
            principal, RbacPermissions.OperationsDefinitionsManage));
        Assert.Throws<OperationsValidationException>(() => kit.Ops.ValidateRuleDraft(
            kit.Org,
            new RuleDraft(
                "Forbidden approval rule",
                null,
                new RuleTriggerDefinition(
                    "event", EventType: "work_item.created", Source: "internal"),
                [],
                [new RuleActionDefinition("approval.approve")],
                kit.Identity.ServiceIdentityId)));

        // A rule in org A that targets an org B project is denied as a cross-
        // organization request before any outbox request or workflow run.
        var crossRule = CreateEnabledWorkflowRule(
            kit.Ops,
            kit.Org,
            kit.Identity.ServiceIdentityId,
            otherProject.ProjectId,
            new RuleTriggerDefinition(
                "event", EventType: "work_item.created", Source: "internal"),
            now,
            now.AddSeconds(1),
            "Cross-org rule");
        const string marker = "SENSITIVE-cross-org-marker";
        kit.Ops.CreateWorkItem(
            kit.Org,
            new WorkItemCreateInput(
                "task", marker, null, "normal", null, null, null, null, null),
            Owner,
            now.AddSeconds(2));

        var runner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, crossRule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, run.Status);
        Assert.Equal("action.denied", run.FailureCode);
        var action = Assert.Single(run.Actions);
        Assert.Equal("denied", action.Status);
        Assert.Equal("project.denied", action.ResultCode);
        Assert.NotNull(run.ExceptionWorkItemId);
        Assert.Empty(QueryOutbox(data.Path, kit.Org, run.RuleRunId));

        // Cross-organization reads and failure lists hide the rule, run and
        // outbox state.
        Assert.Null(kit.Ops.GetRule(otherOrg, crossRule.RuleId));
        Assert.Null(kit.Ops.GetRuleRun(otherOrg, run.RuleRunId));
        Assert.Empty(kit.Ops.ListRuleRuns(otherOrg, crossRule.RuleId));
        Assert.Empty(kit.Ops.ListFailedOutboxRequests(otherOrg));

        // Denial and failure audit metadata carry only safe identifiers/codes,
        // never the source work item title or event payload free text.
        var auditItems = kit.Audit.Query(new AuditQuery(
                Category: "operations", Limit: 200))
            .Items;
        var denied = Assert.Single(
            auditItems, item => item.EventType == "rule.action.denied");
        var failed = Assert.Single(
            auditItems, item => item.EventType == "rule.run.failed");
        AssertMetadataOnlySafe(
            denied.Metadata,
            ["organizationId", "ruleId", "version", "ruleRunId", "actionKind",
                "reasonCode", "operationId", "workItemId", "projectId",
                "targetType", "targetId"],
            marker);
        AssertMetadataOnlySafe(
            failed.Metadata,
            ["organizationId", "ruleId", "version", "ruleRunId", "reasonCode",
                "triggerId", "eventId", "actionKind", "operationId"],
            marker);
        Assert.Equal("project.denied", denied.Metadata.GetProperty("reasonCode").GetString());
        Assert.Equal("action.denied", failed.Metadata.GetProperty("reasonCode").GetString());
        var exception = kit.Ops.GetWorkItem(kit.Org, run.ExceptionWorkItemId!)!;
        Assert.DoesNotContain(marker, exception.Title + exception.Description);
        Assert.DoesNotContain(marker, denied.Metadata.ToString());
        Assert.DoesNotContain(marker, failed.Metadata.ToString());
    }

    [Fact]
    public async Task Phase3_failed_workflow_request_retry_reuses_run_and_starts_one_run()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path);
        var now = DateTimeOffset.UtcNow;
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);
        var project = kit.Projects.CreateInOrganization(
            "Retry workflow project", null, null, "user_owner", kit.Org);
        var rule = CreateEnabledWorkflowRule(
            kit.Ops,
            kit.Org,
            kit.Identity.ServiceIdentityId,
            project.ProjectId,
            new RuleTriggerDefinition(
                "event", EventType: "work_item.created", Source: "internal"),
            now,
            now.AddSeconds(1),
            "Retry workflow rule");
        kit.Rbac.Store.SetServiceIdentityRoles(
            kit.Org, kit.Identity.ServiceIdentityId, [RbacRoles.Viewer], "user_owner");
        kit.Ops.CreateWorkItem(
            kit.Org,
            new WorkItemCreateInput(
                "task", "Trigger retry workflow rule", null, "normal",
                null, null, null, null, null),
            Owner,
            now.AddSeconds(2));

        var runner = new OperationsRuleRunner(
            kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var deniedRun = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, deniedRun.Status);
        Assert.Equal("action.denied", deniedRun.FailureCode);
        var deniedAction = Assert.Single(deniedRun.Actions);
        Assert.Equal("denied", deniedAction.Status);
        Assert.Equal("project.denied", deniedAction.ResultCode);
        Assert.NotNull(deniedRun.ExceptionWorkItemId);
        Assert.Empty(QueryOutbox(data.Path, kit.Org, deniedRun.RuleRunId));

        // Grant the automation identity workflow execution and retry: the
        // same rule run id is reused, one deterministic outbox request is
        // created, and dispatch plus restart produce exactly one workflow run.
        kit.Rbac.Store.SetServiceIdentityRoles(
            kit.Org, kit.Identity.ServiceIdentityId, [RbacRoles.Manager], "user_owner");
        var retried = kit.Ops.RetryRuleRun(
            kit.Org, deniedRun.RuleRunId, DateTimeOffset.UtcNow);
        Assert.NotNull(retried);
        Assert.Equal(RuleRunStatuses.Pending, retried!.Status);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var succeeded = kit.Ops.GetRuleRun(kit.Org, deniedRun.RuleRunId)!;
        Assert.Equal(RuleRunStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.AttemptCount);
        Assert.Equal(deniedRun.ExceptionWorkItemId, succeeded.ExceptionWorkItemId);
        Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Single(
            kit.Ops.ListWorkItems(kit.Org, new WorkItemFilter()),
            item => item.Kind == "exception");
        var outbox = Assert.Single(QueryOutbox(data.Path, kit.Org, deniedRun.RuleRunId));
        Assert.Equal($"rule:{deniedRun.RuleRunId}:0", outbox.RequestKey);
        Assert.Equal("pending", outbox.Status);

        var (dispatcher, workflowRuns, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
        var (restartedDispatcher, _, _) = CreateDispatcher(kit, data.Path);
        Assert.Equal(0, await restartedDispatcher.DispatchOnceAsync());
        var workflowRun = Assert.Single(
            workflowRuns.ListRuns(50, 0, project.ProjectId));
        Assert.Equal($"rule:{deniedRun.RuleRunId}:0", workflowRun.RequestKey);
        var dispatchedOutbox = Assert.Single(
            QueryOutbox(data.Path, kit.Org, deniedRun.RuleRunId));
        Assert.Equal("dispatched", dispatchedOutbox.Status);
        Assert.Equal(workflowRun.RunId, dispatchedOutbox.RunId);
    }

    [Fact]
    public async Task Phase3_failed_outbox_requests_linked_to_operations_are_visible_in_the_failures_api()
    {
        using var data = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var org = OrganizationIds.LocalOrganization;
        var ops = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var (operation, workItem) = CreateOperationAndWorkItem(ops, org, now);
        var created = ops.CreateWorkItemRunRequest(
            org,
            workItem.WorkItemId,
            new OutboxRunRequestInput(
                "project_exit",
                WorkflowId,
                WorkflowVersion,
                "{}",
                null,
                null,
                null,
                "exit-failed-outbox",
                Owner.Type,
                Owner.Id,
                "owner",
                "user_owner",
                null,
                null,
                ["read"]),
            Owner,
            now);
        Assert.NotNull(created);
        Assert.Single(ops.ClaimDueOutboxRequests(
            "dispatcher_exit", now.AddSeconds(30), now));
        var failed = ops.FailOutboxDispatch(
            org,
            created!.Request.OutboxId,
            "dispatcher_exit",
            "The run request could not be dispatched.",
            retryable: false,
            maxAttempts: 3,
            nextAttemptAt: null,
            now.AddSeconds(1));
        Assert.NotNull(failed);
        Assert.True(failed!.Final);
        Assert.Equal(OperationsOutboxStatuses.Failed, failed.Request.Status);

        var listed = Assert.Single(ops.ListFailedOutboxRequests(org));
        Assert.Equal(failed.Request.OutboxId, listed.OutboxId);
        Assert.Equal(operation.OperationId, listed.OperationId);
        Assert.Equal(workItem.WorkItemId, listed.WorkItemId);
        Assert.Equal("exit-failed-outbox", listed.RequestKey);

        // Seed one failed event rule run and one failed time trigger so the
        // HTTP aggregation over all three sources is exercised.
        Assert.Equal(0, ops.EnqueueEventRuleRuns(now.AddSeconds(4)));
        var failedRule = CreateEnabledPriorityRule(
            ops, org, "svc_local_seed", "wi_missing",
            now.AddSeconds(5), now.AddSeconds(6), "Seeded failed rule");
        ops.CreateWorkItem(
            org,
            new WorkItemCreateInput(
                "task", "Seeded failed trigger", null, "normal",
                null, null, null, null, null),
            Owner,
            now.AddSeconds(7));
        Assert.Equal(1, ops.EnqueueEventRuleRuns(now.AddSeconds(8)));
        var claimedRule = Assert.Single(ops.ClaimPendingRuleRuns(
            "seed-rules", now.AddSeconds(40), now.AddSeconds(9)));
        var failedRuleRun = ops.CompleteRuleRun(
            org,
            claimedRule.RuleRunId,
            claimedRule.LeaseToken!,
            RuleRunStatuses.Failed,
            "failed",
            "action.failed",
            null,
            [new RuleRunActionOutcomeRecord(0, "work_item.set_priority", "failed", ResultCode: "action.failed")],
            now.AddSeconds(10));
        Assert.NotNull(failedRuleRun);
        Assert.Equal(failedRule.RuleId, failedRuleRun!.RuleId);

        var timeRule = ops.CreateRule(
            org,
            new RuleDraft(
                "Seeded failed time rule",
                null,
                new RuleTriggerDefinition("time", IntervalSeconds: 60),
                [],
                [
                    new RuleActionDefinition(
                        "work_item.set_priority",
                        new Dictionary<string, JsonElement>
                        {
                            ["workItemId"] = JsonSerializer.SerializeToElement(
                                "wi_missing", OperationsJson.Options),
                        },
                        new Dictionary<string, JsonElement>
                        {
                            ["priority"] = JsonSerializer.SerializeToElement(
                                "urgent", OperationsJson.Options),
                        }),
                ],
                "svc_local_seed"),
            "user_owner",
            now.AddSeconds(11));
        ops.SetRuleStatus(org, timeRule.RuleId, true, timeRule.UpdatedAt, now.AddSeconds(12));
        var claimedTrigger = Assert.Single(ops.ClaimDueTimeTriggers(
            "seed-time", now.AddSeconds(200), now.AddSeconds(80)));
        Assert.True(ops.StartClaimedTimeTrigger(
            org, timeRule.Trigger.TriggerId, claimedTrigger.Run.LeaseToken!, now.AddSeconds(81)));
        var failedTrigger = ops.CompleteTimeTriggerFailure(
            org,
            timeRule.Trigger.TriggerId,
            claimedTrigger.Run.LeaseToken!,
            "action.failed",
            retryable: false,
            now.AddSeconds(82));
        Assert.NotNull(failedTrigger);
        Assert.Equal(TriggerStatuses.Failed, failedTrigger!.Status);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "GET", "/api/operations/failures", out var requirement));
        Assert.Equal(RbacPermissions.OperationsRulesRead, requirement.Permission);
        Assert.True(requirement.HumanOnly);
        Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);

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
        using var response = await client.GetAsync("/api/operations/failures");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(
            operation.OperationId,
            Assert.Single(
                    body.RootElement.GetProperty("failedOutboxRequests").EnumerateArray())
                .GetProperty("operationId").GetString());
        var failedRuns = body.RootElement
            .GetProperty("failedRuleRuns")
            .EnumerateArray()
            .ToArray();
        Assert.Contains(
            failedRuns,
            item => item.GetProperty("ruleRunId").GetString() == failedRuleRun!.RuleRunId);
        var failedTriggers = body.RootElement
            .GetProperty("failedTriggers")
            .EnumerateArray()
            .ToArray();
        Assert.Contains(
            failedTriggers,
            item => item.GetProperty("triggerId").GetString() == timeRule.Trigger.TriggerId
                && item.GetProperty("status").GetString() == TriggerStatuses.Failed);
        Assert.True(body.RootElement.TryGetProperty("asOf", out var asOf));
        Assert.NotEqual(default, asOf.GetDateTimeOffset());
    }

    private static TestKit Setup(string data)
    {
        var security = new SecurityStore(Path.Combine(data, "app.db"));
        var projects = new ProjectStore(Path.Combine(data, "projects.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization(
            "Phase 3 exit org", null, "user_owner");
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
            security,
            projects,
            rbac,
            organization.OrganizationId,
            identity,
            ops,
            auditStore,
            trail,
            diagnostics);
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

    private static RuleRecord CreateEnabledWorkflowRule(
        OperationsStore ops,
        string organizationId,
        string identityId,
        string projectId,
        RuleTriggerDefinition trigger,
        DateTimeOffset createdNow,
        DateTimeOffset enableNow,
        string name)
    {
        var draft = new RuleDraft(
            name,
            null,
            trigger,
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
                            WorkflowId, OperationsJson.Options),
                        ["workflowVersion"] = JsonSerializer.SerializeToElement(
                            WorkflowVersion, OperationsJson.Options),
                    }),
            ],
            identityId);
        var rule = ops.CreateRule(organizationId, draft, "user_owner", createdNow);
        ops.SetRuleStatus(organizationId, rule.RuleId, true, rule.UpdatedAt, enableNow);
        return ops.GetRule(organizationId, rule.RuleId)!;
    }

    private static RuleRecord CreateEnabledPriorityRule(
        OperationsStore ops,
        string organizationId,
        string identityId,
        string workItemId,
        DateTimeOffset createdNow,
        DateTimeOffset enableNow,
        string name)
    {
        var draft = new RuleDraft(
            name,
            null,
            new RuleTriggerDefinition(
                "event", EventType: "work_item.created", Source: "internal"),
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
                            "urgent", OperationsJson.Options),
                    }),
            ],
            identityId);
        var rule = ops.CreateRule(organizationId, draft, "user_owner", createdNow);
        ops.SetRuleStatus(organizationId, rule.RuleId, true, rule.UpdatedAt, enableNow);
        return ops.GetRule(organizationId, rule.RuleId)!;
    }

    private static (OperationRecord Operation, WorkItemRecord WorkItem) CreateOperationAndWorkItem(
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
            "Outbox failure operation",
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
                "Outbox failure work item",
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

    private static List<OutboxRow> QueryOutbox(
        string data,
        string organizationId,
        string sourceId)
    {
        var items = new List<OutboxRow>();
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "operations.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT status, request_key, run_id
            FROM operations_outbox
            WHERE organization_id = $organization AND source_id = $source
            ORDER BY created_at, outbox_id;
            """;
        command.Parameters.AddWithValue("$organization", organizationId);
        command.Parameters.AddWithValue("$source", sourceId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new OutboxRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return items;
    }

    private static void AssertMetadataOnlySafe(
        JsonElement metadata,
        IReadOnlySet<string>? allowedKeys = null,
        string? forbiddenText = null)
    {
        Assert.Equal(JsonValueKind.Object, metadata.ValueKind);
        foreach (var property in metadata.EnumerateObject())
        {
            if (allowedKeys is not null)
            {
                Assert.Contains(property.Name, allowedKeys);
            }

            Assert.Contains(
                property.Value.ValueKind,
                new[] { JsonValueKind.String, JsonValueKind.Number, JsonValueKind.True, JsonValueKind.False });
            Assert.NotEqual(JsonValueKind.Object, property.Value.ValueKind);
            Assert.NotEqual(JsonValueKind.Array, property.Value.ValueKind);
        }

        if (forbiddenText is not null)
        {
            Assert.DoesNotContain(
                forbiddenText, metadata.ToString(), StringComparison.Ordinal);
        }
    }

    private static void AssertMetadataOnlySafe(
        JsonElement metadata,
        string[] allowedKeys,
        string? forbiddenText = null) =>
        AssertMetadataOnlySafe(
            metadata,
            new HashSet<string>(allowedKeys, StringComparer.Ordinal),
            forbiddenText);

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
        SecurityStore Security,
        ProjectStore Projects,
        RbacService Rbac,
        string Org,
        ServiceIdentityRecord Identity,
        OperationsStore Ops,
        AuditStore Audit,
        AuditTrail Trail,
        WorkflowRunStore Diagnostics);

    private sealed record OutboxRow(string Status, string RequestKey, string? RunId);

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
                "storyforge-phase3-exit-" + Guid.NewGuid().ToString("N"));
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
