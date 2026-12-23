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
/// P3.3 tests for automation identity designation, event-triggered rule runs,
/// leases, denied actions, exception visibility and deterministic outbox keys.
/// </summary>
public sealed class OperationsRuleRunsTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor ServiceActor = new("service", "svc_automation");

    [Fact]
    public async Task Store_tracks_designation_rule_run_leases_retry_and_outbox_key()
    {
        using var data = new TempDirectory();
        var security = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(data.Path, "runs.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization("Rules org", null, "user_owner");
        var org = organization.OrganizationId;
        var identity = security.CreateServiceIdentity(
            org, "automation", null, [RbacRoles.Manager], "user_owner",
            "tok_automation", "sf_test", "hash_automation", ["read"], null);
        Assert.Null(RuleAutomationPolicy.ValidateIdentityForDesignation(
            rbac, org, identity.ServiceIdentityId));

        var ownerIdentity = security.CreateServiceIdentity(
            org, "owner-automation", null, [RbacRoles.Owner], "user_owner",
            "tok_owner", "sf_test", "hash_owner", ["read"], null);
        Assert.Equal(
            "identity.role",
            RuleAutomationPolicy.ValidateIdentityForDesignation(
                rbac, org, ownerIdentity.ServiceIdentityId));
        var approveIdentity = security.CreateServiceIdentity(
            org, "approve-automation", null, [RbacRoles.Contributor], "user_owner",
            "tok_approve", "sf_test", "hash_approve", ["read", "approve"], null);
        Assert.Equal(
            "identity.scope",
            RuleAutomationPolicy.ValidateIdentityForDesignation(
                rbac, org, approveIdentity.ServiceIdentityId));

        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        Assert.Null(store.GetAutomationIdentityDesignation(org));
        var designated = store.SetAutomationIdentityDesignation(
            org, identity.ServiceIdentityId, "user_owner", BaseTime);
        Assert.Equal(identity.ServiceIdentityId, designated.ServiceIdentityId);
        Assert.Equal(
            identity.ServiceIdentityId,
            store.GetAutomationIdentityDesignation(org)!.ServiceIdentityId);
        var rollback = designated with { ServiceIdentityId = "svc_old", UpdatedAt = BaseTime };
        store.RollbackAutomationIdentityDesignation(org, rollback);
        Assert.Equal("svc_old", store.GetAutomationIdentityDesignation(org)!.ServiceIdentityId);
        Assert.True(store.ClearAutomationIdentityDesignation(org));
        Assert.Null(store.GetAutomationIdentityDesignation(org));
        store.SetAutomationIdentityDesignation(
            org, identity.ServiceIdentityId, "user_owner", BaseTime);

        var target = store.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        var draft = new RuleDraft(
            "Priority rule",
            null,
            new RuleTriggerDefinition("event", EventType: "work_item.updated", Source: "internal"),
            [],
            [
                new RuleActionDefinition(
                    "work_item.set_priority",
                    new Dictionary<string, JsonElement>
                    {
                        ["workItemId"] = JsonSerializer.SerializeToElement(
                            target.WorkItemId, OperationsJson.Options),
                    },
                    new Dictionary<string, JsonElement>
                    {
                        ["priority"] = JsonSerializer.SerializeToElement(
                            "urgent", OperationsJson.Options),
                    }),
            ],
            identity.ServiceIdentityId);
        var rule = store.CreateRule(org, draft, "user_owner", BaseTime);
        store.SetRuleStatus(org, rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));

        store.UpdateWorkItem(
            org, target.WorkItemId,
            new WorkItemUpdateInput(null, null, null, "high", null, false, null, false, null, null, false),
            null, null, ServiceActor, BaseTime.AddSeconds(2));
        Assert.Equal(1, store.EnqueueEventRuleRuns(BaseTime.AddSeconds(3)));
        Assert.Equal(0, store.EnqueueEventRuleRuns(BaseTime.AddSeconds(4)));
        var runs = store.ListRuleRuns(org, rule.RuleId);
        var run = Assert.Single(runs);
        Assert.StartsWith("rrun_", run.RuleRunId);
        Assert.Equal(RuleRunStatuses.Pending, run.Status);
        Assert.Null(store.GetRuleRun("other_org", run.RuleRunId));

        var firstClaim = Assert.Single(store.ClaimPendingRuleRuns(
            "worker-1", BaseTime.AddSeconds(2), BaseTime.AddSeconds(5)));
        Assert.Equal(1, firstClaim.AttemptCount);
        Assert.Equal("worker-1", firstClaim.ClaimOwner);
        var firstToken = firstClaim.LeaseToken!;
        Assert.Equal(1, store.RecoverExpiredRuleRuns(BaseTime.AddSeconds(10)));
        var secondClaim = Assert.Single(store.ClaimPendingRuleRuns(
            "worker-2", BaseTime.AddSeconds(90), BaseTime.AddSeconds(11)));
        Assert.Equal(2, secondClaim.AttemptCount);
        Assert.NotEqual(firstToken, secondClaim.LeaseToken);
        Assert.Null(store.CompleteRuleRun(
            org, run.RuleRunId, firstToken, RuleRunStatuses.Succeeded,
            "actions_applied", null, null, [], BaseTime.AddSeconds(12)));
        var completed = store.CompleteRuleRun(
            org, run.RuleRunId, secondClaim.LeaseToken!, RuleRunStatuses.Failed,
            "failed", "action.failed", null,
            [new RuleRunActionOutcomeRecord(0, "work_item.set_priority", "failed", ResultCode: "action.failed")],
            BaseTime.AddSeconds(13));
        Assert.NotNull(completed);
        Assert.Equal(RuleRunStatuses.Failed, completed!.Status);
        Assert.Equal("action.failed", completed.FailureCode);
        Assert.Single(completed.Actions);
        Assert.Null(store.CompleteRuleRun(
            org, run.RuleRunId, secondClaim.LeaseToken!, RuleRunStatuses.Succeeded,
            "actions_applied", null, null, [], BaseTime.AddSeconds(14)));

        var retried = store.RetryRuleRun(org, run.RuleRunId, BaseTime.AddSeconds(15));
        Assert.Equal(RuleRunStatuses.Pending, retried!.Status);
        var thirdClaim = Assert.Single(store.ClaimPendingRuleRuns(
            "worker-3", BaseTime.AddSeconds(120), BaseTime.AddSeconds(16)));
        Assert.Equal(run.RuleRunId, thirdClaim.RuleRunId);
        Assert.Equal(3, thirdClaim.AttemptCount);
        Assert.Equal(
            RuleRunStatuses.Succeeded,
            store.CompleteRuleRun(
                org, run.RuleRunId, thirdClaim.LeaseToken!, RuleRunStatuses.Succeeded,
                "actions_applied", null, null,
                [new RuleRunActionOutcomeRecord(0, "work_item.set_priority", "succeeded", ResultCode: "succeeded")],
                BaseTime.AddSeconds(17))!.Status);

        var outbox = store.CreateRuleRunRequest(
            org, run.RuleRunId, 0, "project_1", "sample", "1.0.0", "{}",
            identity.ServiceIdentityId, null, null, BaseTime.AddSeconds(18));
        Assert.NotNull(outbox);
        Assert.True(outbox!.Created);
        Assert.Equal($"rule:{run.RuleRunId}:0", outbox.Request.RequestKey);
        var duplicate = store.CreateRuleRunRequest(
            org, run.RuleRunId, 0, "project_1", "sample", "1.0.0", "{}",
            identity.ServiceIdentityId, null, null, BaseTime.AddSeconds(19));
        Assert.False(duplicate!.Created);
        Assert.Equal(outbox.Request.OutboxId, duplicate.Request.OutboxId);
        Assert.Null(store.CreateRuleRunRequest(
            "other_org", run.RuleRunId, 0, "project_1", "sample", "1.0.0", "{}",
            identity.ServiceIdentityId, null, null, BaseTime.AddSeconds(20)));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Runner_evaluates_once_per_event_audits_action_and_does_not_replay()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, auditStore) = await SetupAsync(data.Path);
        var trail = new AuditTrail(new AuditService(auditStore), data.Path);
        var diagnostics = new WorkflowRunStore(Path.Combine(data.Path, "run-diagnostics.db"));
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);

        ops.SetAutomationIdentityDesignation(
            org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        Assert.Equal(0, ops.EnqueueEventRuleRuns(BaseTime.AddSeconds(1)));
        var rule = ops.CreateRule(org, PriorityRule(target.WorkItemId, identity.ServiceIdentityId), "user_owner", BaseTime);
        ops.SetRuleStatus(org, rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Trigger rule", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime.AddSeconds(2));
        Assert.Equal(1, await runner.ProcessOnceAsync());
        Assert.Equal(0, await runner.ProcessOnceAsync());

        var run = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal(1, run.AttemptCount);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        var action = Assert.Single(run.Actions);
        Assert.Equal("work_item.set_priority", action.ActionKind);
        Assert.Equal("succeeded", action.Status);
        Assert.Equal(target.WorkItemId, action.TargetId);
        Assert.Null(run.ExceptionWorkItemId);
        var auditTypes = auditStore.Query(new AuditQuery(Category: "operations", Limit: 200))
            .Items.Select(item => item.EventType).ToList();
        Assert.Contains("rule.action.executed", auditTypes);
        Assert.DoesNotContain("rule.action.denied", auditTypes);
        Assert.DoesNotContain("rule.run.failed", auditTypes);
        Assert.Empty(diagnostics.QueryDiagnosticOccurrences(
            new DiagnosticOccurrenceQuery { Limit = 10 }).Items);
    }

    [Fact]
    public async Task Denied_action_fails_visibly_writes_exception_and_retry_reuses_run()
    {
        using var data = new TempDirectory();
        var (ops, rbac, org, identity, auditStore) = await SetupAsync(data.Path, RbacRoles.Manager);
        var trail = new AuditTrail(new AuditService(auditStore), data.Path);
        var diagnostics = new WorkflowRunStore(Path.Combine(data.Path, "run-diagnostics.db"));
        var runner = new OperationsRuleRunner(ops, rbac, trail, diagnostics);

        ops.SetAutomationIdentityDesignation(
            org, identity.ServiceIdentityId, "user_owner", BaseTime);
        var target = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Rule target", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime).Current;
        Assert.Equal(0, ops.EnqueueEventRuleRuns(BaseTime.AddSeconds(1)));
        var rule = ops.CreateRule(org, PriorityRule(target.WorkItemId, identity.ServiceIdentityId), "user_owner", BaseTime);
        ops.SetRuleStatus(org, rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        rbac.Store.SetServiceIdentityRoles(
            org, identity.ServiceIdentityId, [RbacRoles.Viewer], "user_owner");
        ops.CreateWorkItem(
            org,
            new WorkItemCreateInput("task", "Trigger rule", null, "normal", null, null, null, null, null),
            ServiceActor,
            BaseTime.AddSeconds(2));
        Assert.Equal(1, await runner.ProcessOnceAsync());

        var deniedRun = Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, deniedRun.Status);
        Assert.Equal("action.denied", deniedRun.FailureCode);
        Assert.Equal("action_denied", deniedRun.Outcome);
        var deniedAction = Assert.Single(deniedRun.Actions);
        Assert.Equal("denied", deniedAction.Status);
        Assert.Equal("permission.denied", deniedAction.ResultCode);
        Assert.Equal("normal", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        Assert.NotNull(deniedRun.ExceptionWorkItemId);
        var exception = ops.GetWorkItem(org, deniedRun.ExceptionWorkItemId!);
        Assert.NotNull(exception);
        Assert.Equal("exception", exception!.Kind);
        Assert.Contains("action.denied", exception.Title + exception.Description);
        var auditTypes = auditStore.Query(new AuditQuery(Category: "operations", Limit: 200))
            .Items.Select(item => item.EventType).ToList();
        Assert.Contains("rule.action.denied", auditTypes);
        Assert.Contains("rule.run.failed", auditTypes);
        Assert.DoesNotContain("rule.action.executed", auditTypes);
        var occurrences = diagnostics.QueryDiagnosticOccurrences(
            new DiagnosticOccurrenceQuery { Limit = 10 }).Items;
        Assert.Contains(occurrences, item => item.Code == "rule.run.failed");
        Assert.Single(ops.ListWorkItems(org, new WorkItemFilter()), item => item.Kind == "exception");

        rbac.Store.SetServiceIdentityRoles(
            org, identity.ServiceIdentityId, [RbacRoles.Manager], "user_owner");
        var retried = ops.RetryRuleRun(org, deniedRun.RuleRunId, BaseTime.AddSeconds(5));
        Assert.Equal(RuleRunStatuses.Pending, retried!.Status);
        Assert.Equal(1, await runner.ProcessOnceAsync());
        var succeeded = ops.GetRuleRun(org, deniedRun.RuleRunId)!;
        Assert.Equal(RuleRunStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.AttemptCount);
        Assert.Equal("urgent", ops.GetWorkItem(org, target.WorkItemId)!.Priority);
        Assert.Equal(deniedRun.RuleRunId, succeeded.RuleRunId);
        Assert.Equal(deniedRun.ExceptionWorkItemId, succeeded.ExceptionWorkItemId);
        Assert.Single(ops.ListWorkItems(org, new WorkItemFilter()), item => item.Kind == "exception");
        Assert.Single(ops.ListRuleRuns(org, rule.RuleId));
    }

    [Fact]
    public async Task Api_designates_identity_runs_rule_and_exposes_safe_results()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();
        var org = OrganizationIds.LocalOrganization;

        string serviceId;
        using (var service = await client.PostAsJsonAsync(
                   $"/api/organizations/{org}/service-identities",
                   new { name = "rule-automation", roles = new[] { "contributor" }, scopes = new[] { "read" } }))
        {
            Assert.Equal(HttpStatusCode.Created, service.StatusCode);
            using var body = JsonDocument.Parse(await service.Content.ReadAsStringAsync());
            serviceId = body.RootElement.GetProperty("serviceIdentityId").GetString()!;
        }

        using (var missing = await client.GetAsync("/api/operations/automation-identity"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var invalid = await SendAsync(
                   client, HttpMethod.Put, "/api/operations/automation-identity",
                   new { serviceIdentityId = "svc_missing" }, "designate-invalid"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Contains(
                "operations.automation-identity-invalid",
                await invalid.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var designate = await SendAsync(
                   client, HttpMethod.Put, "/api/operations/automation-identity",
                   new { serviceIdentityId = serviceId }, "designate-1"))
        {
            Assert.Equal(HttpStatusCode.OK, designate.StatusCode);
            using var body = JsonDocument.Parse(await designate.Content.ReadAsStringAsync());
            Assert.Equal(serviceId, body.RootElement.GetProperty("serviceIdentityId").GetString());
        }

        using (var get = await client.GetAsync("/api/operations/automation-identity"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.NotNull(get.Headers.ETag);
        }

        using (var audit = await client.GetAsync(
                   "/api/audit/events?eventType=automation.identity.changed&limit=50"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("designated", item.GetProperty("metadata").GetProperty("state").GetString());
            Assert.Equal(
                serviceId,
                item.GetProperty("metadata").GetProperty("newIdentityId").GetString());
        }

        var draft = EmitApiDraft(serviceId);
        var ruleId = string.Empty;
        string etag;
        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules", draft, "rule-create-p33"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            etag = create.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            ruleId = body.RootElement.GetProperty("ruleId").GetString()!;
        }

        using (var enable = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/enable",
                   new { }, "rule-enable-p33", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        }

        string integrationConnectionId;
        using (var connection = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/integrations/connections",
                   new
                   {
                       name = "Rule notification hook",
                       adapterKind = "signed_webhook",
                       secretReference = "vault://integrations/rule-hook",
                       status = "active",
                   }, "rule-hook-connection"))
        {
            Assert.Equal(HttpStatusCode.Created, connection.StatusCode);
            using var body = JsonDocument.Parse(await connection.Content.ReadAsStringAsync());
            integrationConnectionId = body.RootElement.GetProperty("connectionId").GetString()!;
        }

        using (var grant = await SendAsync(
                   client, HttpMethod.Post,
                   $"/api/operations/integrations/connections/{integrationConnectionId}/grants",
                   new
                   {
                       granteeType = "rule",
                       granteeId = ruleId,
                       operations = new[] { "notification.deliver" },
                       status = "active",
                   }, "rule-hook-grant"))
        {
            Assert.Equal(HttpStatusCode.Created, grant.StatusCode);
        }

        string workItemId;
        using (var workItem = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/work-items",
                   new { kind = "task", title = "Trigger rule" }, "work-item-p33"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        JsonElement run = default;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var runs = await client.GetAsync($"/api/operations/rule-runs?ruleId={ruleId}");
            Assert.Equal(HttpStatusCode.OK, runs.StatusCode);
            using var body = JsonDocument.Parse(await runs.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items").EnumerateArray().ToArray();
            if (items.Length == 1
                && items[0].GetProperty("status").GetString() == "succeeded")
            {
                run = items[0].Clone();
                break;
            }

            await Task.Delay(200);
        }

        Assert.Equal("succeeded", run.GetProperty("status").GetString());
        var runId = run.GetProperty("ruleRunId").GetString()!;
        var action = Assert.Single(run.GetProperty("actions").EnumerateArray());
        Assert.Equal("event.emit", action.GetProperty("actionKind").GetString());
        Assert.Equal("succeeded", action.GetProperty("status").GetString());
        Assert.Equal(workItemId, action.GetProperty("targetId").GetString());

        using (var one = await client.GetAsync($"/api/operations/rule-runs/{runId}"))
        {
            Assert.Equal(HttpStatusCode.OK, one.StatusCode);
            using var body = JsonDocument.Parse(await one.Content.ReadAsStringAsync());
            Assert.Equal(runId, body.RootElement.GetProperty("ruleRunId").GetString());
        }

        using (var events = await client.GetAsync(
                   "/api/operations/events?eventType=notification.requested&limit=50"))
        {
            Assert.Equal(HttpStatusCode.OK, events.StatusCode);
            using var body = JsonDocument.Parse(await events.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("subjectId").GetString() == workItemId);
        }

        using (var integrations = await client.GetAsync("/api/operations/integrations"))
        {
            Assert.Equal(HttpStatusCode.OK, integrations.StatusCode);
            using var body = JsonDocument.Parse(await integrations.Content.ReadAsStringAsync());
            var queued = Assert.Single(
                body.RootElement.GetProperty("actions").EnumerateArray(),
                item => item.GetProperty("operation").GetString() == "notification.deliver"
                    && item.GetProperty("ruleId").GetString() == ruleId);
            Assert.StartsWith("notif:", queued.GetProperty("idempotencyKey").GetString());
        }

        using (var executed = await client.GetAsync(
                   "/api/audit/events?eventType=rule.action.executed&limit=50"))
        {
            Assert.Equal(HttpStatusCode.OK, executed.StatusCode);
            using var body = JsonDocument.Parse(await executed.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("service", item.GetProperty("actor").GetProperty("type").GetString());
            Assert.Equal(
                serviceId,
                item.GetProperty("actor").GetProperty("id").GetString());
            Assert.Equal(
                runId,
                item.GetProperty("metadata").GetProperty("ruleRunId").GetString());
        }

        using (var clear = await SendAsync(
                   client, HttpMethod.Delete, "/api/operations/automation-identity",
                   new { }, "clear-1"))
        {
            Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        }

        using (var clearAgain = await SendAsync(
                   client, HttpMethod.Delete, "/api/operations/automation-identity",
                   new { }, "clear-2"))
        {
            Assert.Equal(HttpStatusCode.NotFound, clearAgain.StatusCode);
        }

        using (var audit = await client.GetAsync(
                   "/api/audit/events?eventType=automation.identity.changed&limit=50"))
        {
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var states = body.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("metadata").GetProperty("state").GetString())
                .ToList();
            Assert.Contains("designated", states);
            Assert.Contains("cleared", states);
        }
    }

    [Fact]
    public void P33_routes_are_human_only_and_use_rule_permissions()
    {
        foreach (var (method, pattern, permission) in new[]
                 {
                     ("GET", "/api/operations/automation-identity",
                         RbacPermissions.OperationsRulesRead),
                     ("PUT", "/api/operations/automation-identity",
                         RbacPermissions.OperationsRulesManage),
                     ("DELETE", "/api/operations/automation-identity",
                         RbacPermissions.OperationsRulesManage),
                     ("GET", "/api/operations/rule-runs",
                         RbacPermissions.OperationsRulesRead),
                     ("GET", "/api/operations/rule-runs/{ruleRunId}",
                         RbacPermissions.OperationsRulesRead),
                     ("POST", "/api/operations/rule-runs/{ruleRunId}/retry",
                         RbacPermissions.OperationsRulesManage),
                 })
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement));
            Assert.Equal(permission, requirement.Permission);
            Assert.True(requirement.HumanOnly);
            Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);
        }
    }

    private static RuleDraft PriorityRule(string workItemId, string identityId) => new(
        "Priority rule",
        null,
        new RuleTriggerDefinition("event", EventType: "work_item.created", Source: "internal"),
        [],
        [
            new RuleActionDefinition(
                "work_item.set_priority",
                new Dictionary<string, JsonElement>
                {
                    ["workItemId"] = JsonSerializer.SerializeToElement(workItemId, OperationsJson.Options),
                },
                new Dictionary<string, JsonElement>
                {
                    ["priority"] = JsonSerializer.SerializeToElement("urgent", OperationsJson.Options),
                }),
        ],
        identityId);

    private static Dictionary<string, object?> EmitApiDraft(string identity) => new()
    {
        ["name"] = "Notify new work",
        ["description"] = "Emit a notification request",
        ["trigger"] = new Dictionary<string, object?>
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
                    ["conditionKey"] = "new_work_open",
                    ["attentionType"] = "review",
                    ["severity"] = "normal",
                },
            },
        },
        ["automationIdentityId"] = identity,
    };

    private static Task<(OperationsStore Ops, RbacService Rbac, string Org, ServiceIdentityRecord Identity, AuditStore Audit)>
        SetupAsync(string data, string role = RbacRoles.Manager)
    {
        var security = new SecurityStore(Path.Combine(data, "app.db"));
        var projects = new ProjectStore(Path.Combine(data, "runs.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization("Rules org", null, "user_owner");
        var identity = security.CreateServiceIdentity(
            organization.OrganizationId,
            "automation",
            null,
            [role],
            "user_owner",
            "tok_" + Guid.NewGuid().ToString("N"),
            "sf_test",
            "hash_" + Guid.NewGuid().ToString("N"),
            ["read"],
            null);
        var ops = new OperationsStore(Path.Combine(data, "operations.db"));
        var audit = new AuditStore(Path.Combine(data, "audit.db"));
        return Task.FromResult(
            (ops, rbac, organization.OrganizationId, identity, audit));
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
                "storyforge-operations-rule-runs-" + Guid.NewGuid().ToString("N"));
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
