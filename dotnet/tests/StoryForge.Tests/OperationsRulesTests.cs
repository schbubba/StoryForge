using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// P3.2 tests for versioned rules and triggers, RBAC, audit and read-only
/// dry-run evaluation.
/// </summary>
public sealed class OperationsRulesTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Rule_drafts_validate_catalogue_limits_paths_and_trigger_shapes()
    {
        var valid = BaseDraft();
        var normal = RuleDefinitionValidator.Normalize(valid);
        Assert.Equal("Escalate new work", normal.Name);
        Assert.Equal("phase3-v1", normal.CatalogueVersion);
        Assert.Single(normal.Conditions!);
        Assert.Single(normal.Actions!);

        AssertInvalid(valid with { AutomationIdentityId = "user_1" });
        AssertInvalid(valid with { Trigger = null });
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "event", EventType: "work_item.created", IntervalSeconds: 60)));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "event", EventType: "unknown.event")));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "event", EventType: "work_item.created", Source: "https://example.com")));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", FixedAt: new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.FromHours(2)))));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", FixedAt: BaseTime, IntervalSeconds: 60)));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", IntervalSeconds: 30)));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", DaysOfWeek: ["mon"], LocalTime: "09:00", TimeZone: "Local")));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", DaysOfWeek: ["mon", "mon"], LocalTime: "09:00", TimeZone: "UTC")));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", Reference: "record.due_at", OffsetSeconds: 300)));
        AssertInvalid(Draft(trigger: new RuleTriggerDefinition(
            "time", Reference: "work_item.due_at", OffsetSeconds: 0)));
        var weekly = RuleDefinitionValidator.Normalize(Draft(trigger:
            new RuleTriggerDefinition(
                "time", DaysOfWeek: ["mon"], LocalTime: "09:00", TimeZone: "UTC")));
        Assert.Equal("time", weekly.Trigger!.Kind);

        var relative = RuleDefinitionValidator.Normalize(Draft(trigger:
            new RuleTriggerDefinition(
                "time", Reference: "commitment.due_at", OffsetSeconds: -300)));
        Assert.Equal(-300, relative.Trigger!.OffsetSeconds);

        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.state", "within business hours", "open"),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.token", "==", "secret"),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("record.fields.unknown", "==", "x"),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.state", "contains", new Dictionary<string, object?>
            {
                ["script"] = "alert(1)",
            }),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.state", "==", "https://evil.example"),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.state", "in", Array.Empty<string>()),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.state", "==", "open", valuePath: "event.source"),
        ]));
        AssertInvalid(BaseDraft(conditions:
        [
            Condition("event.payload.state", "is empty", "open"),
        ]));
        AssertInvalid(BaseDraft(conditions:
            Enumerable.Range(0, 17)
                .Select(index => Condition("event.payload.state", "==", "open"))
                .ToArray()));

        AssertInvalid(BaseDraft(actions:
        [
            Action("work_item.transition", ["workItemId"], []),
        ]));
        AssertInvalid(BaseDraft(actions:
        [
            Action("workflow.run.request",
                ["projectId"],
                ["workflowId", "workflowVersion"],
                [new { script = "alert(1)" }]),
        ]));
        AssertInvalid(BaseDraft(actions:
        [
            Action("event.emit", [], [], target: null, fields: new Dictionary<string, object?>
            {
                ["type"] = "external.webhook",
                ["subjectType"] = "operation",
                ["subjectId"] = "op_1",
                ["conditionKey"] = "key",
                ["attentionType"] = "review",
                ["severity"] = "normal",
            }),
        ]));
        AssertInvalid(BaseDraft(actions:
            Enumerable.Range(0, 9)
                .Select(_ => Action("event.emit", [], [], fields: EmitFields()))
                .ToArray()));
        AssertInvalid(BaseDraft(actions:
        [
            new RuleActionDefinition("run.script", new Dictionary<string, JsonElement>(),
                new Dictionary<string, JsonElement>(), null),
        ]));
    }

    [Fact]
    public void Store_persists_versioned_rules_triggers_and_keeps_versions_immutable()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        store.Initialize();

        var created = store.CreateRule("org_a", BaseDraft(), "user_owner", BaseTime);
        Assert.StartsWith("rule_", created.RuleId);
        Assert.StartsWith("trg_", created.Trigger.TriggerId);
        Assert.Equal(RuleStates.Disabled, created.Status);
        Assert.Equal(1, created.Version);
        Assert.False(created.Trigger.Enabled);

        Assert.Null(store.GetRule("org_b", created.RuleId));

        var updated = store.SetRuleStatus(
            "org_a", created.RuleId, enabled: true, created.UpdatedAt, BaseTime.AddMinutes(1));
        Assert.NotNull(updated);
        Assert.Equal(RuleStates.Enabled, updated!.Status);
        Assert.True(updated.Trigger.Enabled);

        var next = store.CreateRuleVersion(
            "org_a",
            created.RuleId,
            BaseDraft(trigger: new RuleTriggerDefinition(
                "time", Reference: "work_item.due_at", OffsetSeconds: 600)),
            updated.UpdatedAt,
            BaseTime.AddMinutes(2));
        Assert.NotNull(next);
        Assert.Equal(2, next!.Version);
        Assert.True(next.Trigger.Enabled);
        var prior = store.GetRule("org_a", created.RuleId, 1);
        Assert.NotNull(prior);
        Assert.False(prior!.Trigger.Enabled);
        Assert.Equal("event", prior.Trigger.Kind);

        var disabled = store.SetRuleStatus(
            "org_a", created.RuleId, enabled: false, next.UpdatedAt, BaseTime.AddMinutes(3));
        Assert.NotNull(disabled);
        Assert.False(disabled!.Trigger.Enabled);
        Assert.Throws<OperationsConflictException>(() =>
            store.SetRuleStatus(
                "org_a", created.RuleId, enabled: false, disabled.UpdatedAt,
                BaseTime.AddMinutes(4)));

        Assert.Single(store.ListRules("org_a"));
        Assert.Single(store.ListRules("org_a", "disabled"));
        Assert.Empty(store.ListRules("org_a", "enabled"));
        Assert.Equal(2, store.ListTriggers("org_a").Count);
        Assert.Single(store.ListTriggers("org_a", kind: "time"));
        var trigger = store.GetTrigger("org_a", next.Trigger.TriggerId);
        Assert.NotNull(trigger);
        Assert.Equal("time", trigger!.Kind);
        Assert.Null(store.GetTrigger("org_b", next.Trigger.TriggerId));

        var samplePayload = JsonSerializer.SerializeToElement(
            new { state = "open" }, OperationsJson.Options);
        var dryRun = store.DryRunRule(
            "org_a",
            created.RuleId,
            2,
            new RuleSampleEvent(
                "work_item.created", "internal", "work_item", "wi_1", null, samplePayload),
            null,
            BaseTime);
        Assert.NotNull(dryRun);
        Assert.True(dryRun!.TriggerMatched);
        Assert.True(dryRun.Matched);
        Assert.Null(store.DryRunRule("org_b", created.RuleId, null,
            new RuleSampleEvent("work_item.created", "internal"), null, BaseTime));

        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data.Path, "operations.db")}");
        connection.Open();
        using (var update = connection.CreateCommand())
        {
            update.CommandText =
                "UPDATE rule_versions SET trigger_json = '{}' WHERE rule_id = $rule;";
            update.Parameters.AddWithValue("$rule", created.RuleId);
            Assert.Throws<SqliteException>(() => update.ExecuteNonQuery());
        }

        using (var delete = connection.CreateCommand())
        {
            delete.CommandText =
                "DELETE FROM rule_versions WHERE rule_id = $rule;";
            delete.Parameters.AddWithValue("$rule", created.RuleId);
            Assert.Throws<SqliteException>(() => delete.ExecuteNonQuery());
        }

        RuleRecordFieldMetadata? RecordFields(string name) => name switch
        {
            "department" => new RuleRecordFieldMetadata("department", null),
            "email" => new RuleRecordFieldMetadata("email", "personal"),
            _ => null,
        };
        var recordDraft = BaseDraft(conditions: [Condition("record.fields.department", "==", "sales")]);
        Assert.NotNull(RuleDefinitionValidator.Normalize(recordDraft, RecordFields));
        Assert.Throws<OperationsValidationException>(() =>
            RuleDefinitionValidator.Normalize(
                BaseDraft(conditions: [Condition("record.fields.email", "==", "a@b.c")]),
                RecordFields));
        Assert.Throws<OperationsValidationException>(() =>
            RuleDefinitionValidator.Normalize(
                BaseDraft(conditions: [Condition("record.fields.unknown", "==", "x")]),
                RecordFields));
    }

    [Fact]
    public async Task Api_rule_lifecycle_validate_dry_run_audit_and_no_dry_run_side_effects()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        string serviceId;
        using (var serviceResponse = await client.PostAsJsonAsync(
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
                   new { name = "automation", roles = new[] { "contributor" }, scopes = new[] { "read" } }))
        {
            Assert.Equal(HttpStatusCode.Created, serviceResponse.StatusCode);
            using var serviceBody = JsonDocument.Parse(
                await serviceResponse.Content.ReadAsStringAsync());
            serviceId = serviceBody.RootElement.GetProperty("serviceIdentityId").GetString()!;
        }

        using (var designate = await SendAsync(
                   client, HttpMethod.Put, "/api/operations/automation-identity",
                   new { serviceIdentityId = serviceId },
                   idempotencyKey: "designate-automation-p32"))
        {
            Assert.Equal(HttpStatusCode.OK, designate.StatusCode);
        }

        var draft = ApiDraft(serviceId);
        var invalidDraft = ApiDraft(serviceId);
        var invalidConditions = (List<object>)invalidDraft["conditions"]!;
        ((Dictionary<string, object?>)invalidConditions[0])["operator"] =
            "within business hours";
        using (var invalid = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   invalidDraft, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var problem = await invalid.Content.ReadAsStringAsync();
            Assert.Contains("operations.rule-invalid", problem, StringComparison.Ordinal);
        }

        var unknownDraft = ApiDraft(serviceId);
        unknownDraft["script"] = "alert(1)";
        using (var unknownMember = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   unknownDraft, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownMember.StatusCode);
        }

        using (var missingIdentity = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules",
                   ApiDraft("svc_missing"), idempotencyKey: "rule-missing-identity"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingIdentity.StatusCode);
        }

        using (var valid = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   draft, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            using var body = JsonDocument.Parse(await valid.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("valid").GetBoolean());
        }

        string projectId;
        using (var project = await client.PostAsJsonAsync(
                   "/api/projects", new { name = "Rules project" }))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            using var body = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
            projectId = body.RootElement.GetProperty("projectId").GetString()!;
        }

        Dictionary<string, object?> WorkflowDraft(string project, string version) => new()
        {
            ["name"] = "Request workflow run",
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
                    ["kind"] = "workflow.run.request",
                    ["target"] = new Dictionary<string, object?> { ["projectId"] = project },
                    ["fields"] = new Dictionary<string, object?>
                    {
                        ["workflowId"] = "example-story",
                        ["workflowVersion"] = version,
                    },
                },
            },
            ["automationIdentityId"] = serviceId,
        };
        using (var workflowValid = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   WorkflowDraft(projectId, "1.0.0"), idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, workflowValid.StatusCode);
        }

        using (var workflowMissing = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   WorkflowDraft(projectId, "9.9.9"), idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, workflowMissing.StatusCode);
        }

        using (var projectMissing = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   WorkflowDraft("project_missing", "1.0.0"), idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, projectMissing.StatusCode);
        }

        using (var import = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   idempotencyKey: "rules-import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationId;
        using (var operation = await SendAsync(
                   client, HttpMethod.Post, "/api/operations", new
                   {
                       operationTypeKey = "engagement",
                       title = "Rules engagement",
                       fields = new
                       {
                           engagement_summary = "Intake summary",
                           service_line = "advisory",
                       },
                   }, idempotencyKey: "rules-operation"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        Dictionary<string, object?> TransitionDraft(string operation, string targetState) => new()
        {
            ["name"] = "Transition operation",
            ["trigger"] = new Dictionary<string, object?>
            {
                ["kind"] = "event",
                ["eventType"] = "operation.updated",
                ["source"] = "internal",
            },
            ["conditions"] = new List<object>(),
            ["actions"] = new List<object>
            {
                new Dictionary<string, object?>
                {
                    ["kind"] = "operation.transition",
                    ["target"] = new Dictionary<string, object?> { ["operationId"] = operation },
                    ["fields"] = new Dictionary<string, object?> { ["targetState"] = targetState },
                },
            },
            ["automationIdentityId"] = serviceId,
        };
        using (var badTransition = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   TransitionDraft(operationId, "nonsense"), idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badTransition.StatusCode);
        }

        using (var goodTransition = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   TransitionDraft(operationId, "active"), idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, goodTransition.StatusCode);
        }

        using (var terminalTransition = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   TransitionDraft(operationId, "cancelled"), idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, terminalTransition.StatusCode);
        }

        var mappedProjectDraft = WorkflowDraft(projectId, "1.0.0");
        ((Dictionary<string, object?>)((List<object>)mappedProjectDraft["actions"]!)[0]!)
            ["target"] = new Dictionary<string, object?>
            {
                ["projectId"] = new Dictionary<string, string>
                {
                    ["path"] = "event.payload.projectId",
                },
            };
        using (var mappedProject = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules/validate",
                   mappedProjectDraft, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, mappedProject.StatusCode);
        }

        var kernelDraft = ApiDraft(serviceId);
        kernelDraft["name"] = "Kernel state rule";
        kernelDraft["trigger"] = new Dictionary<string, object?>
        {
            ["kind"] = "event",
            ["eventType"] = "operation.updated",
            ["source"] = "internal",
        };
        kernelDraft["conditions"] = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["path"] = "operation.state",
                ["operator"] = "==",
                ["value"] = "intake",
            },
        };
        string kernelRuleId;
        using (var kernelCreate = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules",
                   kernelDraft, idempotencyKey: "kernel-rule-create"))
        {
            Assert.Equal(HttpStatusCode.Created, kernelCreate.StatusCode);
            using var body = JsonDocument.Parse(await kernelCreate.Content.ReadAsStringAsync());
            kernelRuleId = body.RootElement.GetProperty("ruleId").GetString()!;
        }

        using (var kernelDryRun = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{kernelRuleId}/test",
                   new
                   {
                       sampleEvent = new
                       {
                           eventType = "operation.updated",
                           source = "internal",
                           subjectType = "operation",
                           subjectId = operationId,
                           payload = new { state = "intake" },
                       },
                   }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, kernelDryRun.StatusCode);
            using var body = JsonDocument.Parse(await kernelDryRun.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("matched").GetBoolean());
            Assert.True(body.RootElement.GetProperty("conditions")[0]
                .GetProperty("matched").GetBoolean());
        }

        string ruleId;
        string etag;
        using (var noKey = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules",
                   draft, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        }

        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules",
                   draft, idempotencyKey: "rule-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            etag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(etag));
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            var root = body.RootElement;
            ruleId = root.GetProperty("ruleId").GetString()!;
            Assert.StartsWith("rule_", ruleId);
            Assert.Equal("disabled", root.GetProperty("status").GetString());
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.Equal("event", root.GetProperty("trigger").GetProperty("kind").GetString());
            Assert.False(root.GetProperty("trigger").GetProperty("enabled").GetBoolean());
            Assert.StartsWith(
                "trg_", root.GetProperty("trigger").GetProperty("triggerId").GetString());
            Assert.Empty(root.GetProperty("conditions").EnumerateArray().Skip(1));
        }

        using (var replay = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/rules",
                   draft, idempotencyKey: "rule-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var detail = await client.GetAsync($"/api/operations/rules/{ruleId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            Assert.Equal(etag, detail.Headers.ETag?.Tag);
        }

        using (var listed = await client.GetAsync("/api/operations/rules"))
        {
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            using var body = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var triggers = await client.GetAsync("/api/operations/triggers"))
        {
            Assert.Equal(HttpStatusCode.OK, triggers.StatusCode);
            using var body = JsonDocument.Parse(await triggers.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var published = await client.GetAsync(
                   "/api/audit/events?eventType=rule.published&limit=200"))
        {
            using var body = JsonDocument.Parse(await published.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("items").GetArrayLength());
        }

        // Dry-run must not write events, timeline, outbox or audit rows.
        var before = await TableCountsAsync(data.Path);
        var beforeAudit = await OperationsAuditCountAsync(client);
        using (var dryRun = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/test",
                   new
                   {
                       version = 1,
                       sampleEvent = new
                       {
                           eventType = "work_item.created",
                           source = "internal",
                           subjectType = "operation",
                           subjectId = "op_demo",
                           payload = new { state = "open" },
                       },
                   }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, dryRun.StatusCode);
            using var body = JsonDocument.Parse(await dryRun.Content.ReadAsStringAsync());
            var root = body.RootElement;
            Assert.True(root.GetProperty("triggerMatched").GetBoolean());
            Assert.True(root.GetProperty("matched").GetBoolean());
            var condition = root.GetProperty("conditions").EnumerateArray().Single();
            Assert.True(condition.GetProperty("matched").GetBoolean());
            var planned = root.GetProperty("plannedActions").EnumerateArray().Single();
            Assert.Equal("event.emit", planned.GetProperty("kind").GetString());
            Assert.Equal(
                "op_demo",
                planned.GetProperty("fields").GetProperty("subjectId").GetString());
        }

        var after = await TableCountsAsync(data.Path);
        Assert.Equal(before, after);
        Assert.Equal(beforeAudit, await OperationsAuditCountAsync(client));

        using (var mismatched = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/test",
                   new
                   {
                       sampleEvent = new
                       {
                           eventType = "operation.cancelled",
                           source = "internal",
                           subjectType = "operation",
                           subjectId = "op_demo",
                           payload = new { state = "open" },
                       },
                   }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, mismatched.StatusCode);
            using var body = JsonDocument.Parse(await mismatched.Content.ReadAsStringAsync());
            Assert.False(body.RootElement.GetProperty("triggerMatched").GetBoolean());
            Assert.False(body.RootElement.GetProperty("matched").GetBoolean());
        }

        using (var badSample = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/test",
                   new
                   {
                       sampleEvent = new
                       {
                           eventType = "work_item.created",
                           source = "https://evil.example",
                           payload = new { state = "open" },
                       },
                   }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badSample.StatusCode);
        }

        using (var badEtag = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/enable",
                   new { }, idempotencyKey: "rule-enable-bad", ifMatch: "\"wrong-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, badEtag.StatusCode);
        }

        using (var enable = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/enable",
                   new { }, idempotencyKey: "rule-enable-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
            etag = enable.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await enable.Content.ReadAsStringAsync());
            Assert.Equal("enabled", body.RootElement.GetProperty("status").GetString());
            Assert.True(body.RootElement.GetProperty("trigger").GetProperty("enabled").GetBoolean());
        }

        using (var enableAgain = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/enable",
                   new { }, idempotencyKey: "rule-enable-replay", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, enableAgain.StatusCode);
        }

        using (var disable = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/disable",
                   new { }, idempotencyKey: "rule-disable-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
            etag = disable.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await disable.Content.ReadAsStringAsync());
            Assert.Equal("disabled", body.RootElement.GetProperty("status").GetString());
            Assert.False(body.RootElement.GetProperty("trigger").GetProperty("enabled").GetBoolean());
        }

        var updatedDraft = ApiDraft(serviceId);
        updatedDraft["name"] = "Escalate new work v2";
        updatedDraft["trigger"] = new Dictionary<string, object?>
        {
            ["kind"] = "time",
            ["reference"] = "work_item.due_at",
            ["offsetSeconds"] = 600,
        };
        using (var version = await SendAsync(
                   client, HttpMethod.Post, $"/api/operations/rules/{ruleId}/versions",
                   updatedDraft, idempotencyKey: "rule-version-2", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Created, version.StatusCode);
            etag = version.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await version.Content.ReadAsStringAsync());
            var root = body.RootElement;
            Assert.Equal(2, root.GetProperty("version").GetInt32());
            Assert.Equal(2, root.GetProperty("currentVersion").GetInt32());
            Assert.Equal("Escalate new work v2", root.GetProperty("name").GetString());
            Assert.Equal("time", root.GetProperty("trigger").GetProperty("kind").GetString());
        }

        using (var oldVersion = await client.GetAsync(
                   $"/api/operations/rules/{ruleId}?version=1"))
        {
            Assert.Equal(HttpStatusCode.OK, oldVersion.StatusCode);
            using var body = JsonDocument.Parse(await oldVersion.Content.ReadAsStringAsync());
            Assert.Equal("Escalate new work", body.RootElement.GetProperty("name").GetString());
            Assert.Equal("event", body.RootElement.GetProperty("trigger").GetProperty("kind").GetString());
        }

        using (var validateVersion = await SendAsync(
                   client, HttpMethod.Post,
                   $"/api/operations/rules/{ruleId}/versions/2/validate",
                   null, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, validateVersion.StatusCode);
        }

        using (var audit = await client.GetAsync("/api/audit/events?category=operations&limit=200"))
        {
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var eventTypes = body.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("eventType").GetString())
                .ToList();
            Assert.Equal(3, eventTypes.Count(type => type == "rule.published"));
            Assert.Single(eventTypes, type => type == "rule.enabled");
            Assert.Single(eventTypes, type => type == "rule.disabled");
            Assert.DoesNotContain("trigger.changed", eventTypes);
        }

        using (var missing = await client.GetAsync("/api/operations/rules/rule_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var missingTrigger = await client.GetAsync(
                   "/api/operations/triggers/trg_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingTrigger.StatusCode);
        }
    }

    [Fact]
    public async Task Api_rules_reject_service_actors_and_hide_cross_organization_ids()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string serviceId;
        string serviceToken;
        using (var service = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
                   new { name = "rule-runner", roles = new[] { "manager" }, scopes = new[] { "read" } },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, service.StatusCode);
            using var body = JsonDocument.Parse(await service.Content.ReadAsStringAsync());
            serviceId = body.RootElement.GetProperty("serviceIdentityId").GetString()!;
            serviceToken = body.RootElement.GetProperty("token").GetString()!;
        }

        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", serviceToken);
        using (var list = await serviceClient.GetAsync("/api/operations/rules"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }

        using (var create = await SendAsync(
                   owner, HttpMethod.Post, "/api/operations/rules",
                   ApiDraft(serviceId), idempotencyKey: "cross-org-rule", csrf: csrf))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            var ruleId = body.RootElement.GetProperty("ruleId").GetString()!;
            var triggerId = body.RootElement.GetProperty("trigger").GetProperty("triggerId").GetString()!;

            string otherOrg;
            using (var orgCreate = await SendNetworkAsync(
                       owner, HttpMethod.Post, "/api/organizations",
                       new { name = "Other rules org" }, csrf))
            {
                Assert.Equal(HttpStatusCode.Created, orgCreate.StatusCode);
                using var orgBody = JsonDocument.Parse(await orgCreate.Content.ReadAsStringAsync());
                otherOrg = orgBody.RootElement.GetProperty("organizationId").GetString()!;
            }

            using (var switchOrg = await SendNetworkAsync(
                       owner, HttpMethod.Put, "/api/organizations/active",
                       new { organizationId = otherOrg }, csrf))
            {
                Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
            }

            using (var crossRule = await owner.GetAsync($"/api/operations/rules/{ruleId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, crossRule.StatusCode);
            }

            using (var crossTrigger = await owner.GetAsync(
                       $"/api/operations/triggers/{triggerId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, crossTrigger.StatusCode);
            }

            using (var crossDryRun = await SendNetworkAsync(
                       owner, HttpMethod.Post, $"/api/operations/rules/{ruleId}/test",
                       new
                       {
                           sampleEvent = new
                           {
                               eventType = "work_item.created",
                               source = "internal",
                               payload = new { state = "open" },
                           },
                       }, csrf))
            {
                Assert.Equal(HttpStatusCode.NotFound, crossDryRun.StatusCode);
            }
        }
    }

    [Fact]
    public void Rules_rbac_is_org_scoped_human_only_and_least_privilege()
    {
        foreach (var permission in new[]
                 {
                     RbacPermissions.OperationsRulesRead,
                     RbacPermissions.OperationsRulesManage,
                 })
        {
            Assert.Contains(permission, RbacPermissions.All);
            Assert.Contains(permission, RbacPermissions.OrganizationScoped);
            Assert.DoesNotContain(permission, RbacPermissions.ProjectScoped);
            Assert.Contains(permission, RbacCatalog.PermissionsForScopes(["admin"]));
            foreach (var scope in new[] { "run", "agent", "approve" })
            {
                Assert.DoesNotContain(
                    permission, RbacCatalog.PermissionsForScopes([scope]));
            }

            foreach (var role in new[]
                     {
                         RbacRoles.Contributor,
                         RbacRoles.Viewer,
                     })
            {
                Assert.DoesNotContain(permission, RbacCatalog.PermissionsForRole(role));
            }
        }

        Assert.Contains(
            RbacPermissions.OperationsRulesRead,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        Assert.DoesNotContain(
            RbacPermissions.OperationsRulesManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        foreach (var role in new[] { RbacRoles.Owner, RbacRoles.Administrator })
        {
            Assert.Contains(
                RbacPermissions.OperationsRulesRead,
                RbacCatalog.PermissionsForRole(role));
            Assert.Contains(
                RbacPermissions.OperationsRulesManage,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var (method, pattern, permission) in new[]
                 {
                     ("GET", "/api/operations/rules", RbacPermissions.OperationsRulesRead),
                     ("POST", "/api/operations/rules", RbacPermissions.OperationsRulesManage),
                     ("POST", "/api/operations/rules/validate",
                         RbacPermissions.OperationsRulesManage),
                     ("GET", "/api/operations/rules/{ruleId}",
                         RbacPermissions.OperationsRulesRead),
                     ("POST", "/api/operations/rules/{ruleId}/versions",
                         RbacPermissions.OperationsRulesManage),
                     ("POST", "/api/operations/rules/{ruleId}/versions/{version:int}/validate",
                         RbacPermissions.OperationsRulesManage),
                     ("POST", "/api/operations/rules/{ruleId}/enable",
                         RbacPermissions.OperationsRulesManage),
                     ("POST", "/api/operations/rules/{ruleId}/disable",
                         RbacPermissions.OperationsRulesManage),
                     ("POST", "/api/operations/rules/{ruleId}/test",
                         RbacPermissions.OperationsRulesManage),
                     ("GET", "/api/operations/triggers",
                         RbacPermissions.OperationsRulesRead),
                     ("GET", "/api/operations/triggers/{triggerId}",
                         RbacPermissions.OperationsRulesRead),
                 })
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement));
            Assert.Equal(permission, requirement.Permission);
            Assert.True(requirement.HumanOnly);
            Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);
        }
    }

    private static RuleDraft BaseDraft(
        RuleTriggerDefinition? trigger = null,
        IReadOnlyList<RuleConditionDefinition>? conditions = null,
        IReadOnlyList<RuleActionDefinition>? actions = null) =>
        new(
            "Escalate new work",
            "Notify when new work opens",
            trigger ?? new RuleTriggerDefinition(
                "event", EventType: "work_item.created", Source: "internal"),
            conditions ?? [Condition("event.payload.state", "==", "open")],
            actions ?? [EmitAction()],
            "svc_automation");

    private static RuleTriggerDefinition TimeTrigger() =>
        new("time", Reference: "work_item.due_at", OffsetSeconds: 600);

    private static RuleDraft Draft(
        RuleTriggerDefinition? trigger = null,
        IReadOnlyList<RuleConditionDefinition>? conditions = null,
        IReadOnlyList<RuleActionDefinition>? actions = null) =>
        BaseDraft(trigger, conditions, actions);

    private static RuleConditionDefinition Condition(
        string path,
        string op,
        object? value = null,
        string? valuePath = null)
    {
        JsonElement? element = value is null
            ? null
            : JsonSerializer.SerializeToElement(value, OperationsJson.Options);
        return new RuleConditionDefinition(path, op, element, valuePath);
    }

    private static RuleActionDefinition EmitAction() => new(
        "event.emit",
        new Dictionary<string, JsonElement>(),
        Fields);

    private static Dictionary<string, object?> EmitFields() => new()
    {
        ["type"] = "notification.requested",
        ["subjectType"] = "operation",
        ["subjectId"] = new Dictionary<string, string> { ["path"] = "event.subject.id" },
        ["conditionKey"] = "new_work_open",
        ["attentionType"] = "review",
        ["severity"] = "normal",
    };

    private static Dictionary<string, JsonElement> Fields =>
        EmitFields().ToDictionary(
            pair => pair.Key,
            pair => JsonSerializer.SerializeToElement(pair.Value, OperationsJson.Options));

    private static RuleActionDefinition Action(
        string kind,
        string[] targetKeys,
        string[] fieldKeys,
        object[]? inputs = null,
        Dictionary<string, object?>? target = null,
        Dictionary<string, object?>? fields = null)
    {
        var targetMap = target ?? targetKeys.ToDictionary(
            key => key,
            key => (object?)"op_target");
        var fieldMap = fields ?? fieldKeys.ToDictionary(
            key => key,
            key => key switch
            {
                "priority" => (object?)"high",
                "assigneeType" => "person",
                "assigneeId" => "user_1",
                "workflowId" => "sample",
                "workflowVersion" => "1.0.0",
                "targetState" => "in_progress",
                _ => "value",
            });
        return new RuleActionDefinition(
            kind,
            targetKeys.Length == 0 && target is null
                ? new Dictionary<string, JsonElement>()
                : targetMap.ToDictionary(
                    pair => pair.Key,
                    pair => JsonSerializer.SerializeToElement(pair.Value, OperationsJson.Options)),
            fieldKeys.Length == 0 && fields is null
                ? new Dictionary<string, JsonElement>()
                : fieldMap.ToDictionary(
                    pair => pair.Key,
                    pair => JsonSerializer.SerializeToElement(pair.Value, OperationsJson.Options)),
            inputs is null
                ? null
                : inputs.Select(item =>
                    {
                        var element = JsonSerializer.SerializeToElement(item, OperationsJson.Options);
                        return element;
                    }).ToArray()
                    .Length == 0
                    ? null
                    : new Dictionary<string, JsonElement>
                    {
                        ["prompt"] = JsonSerializer.SerializeToElement(
                            inputs[0], OperationsJson.Options),
                    });
    }

    private static void AssertInvalid(RuleDraft draft)
    {
        var exception = Assert.Throws<OperationsValidationException>(() =>
            RuleDefinitionValidator.Normalize(draft));
        Assert.Equal("operations.rule-invalid", exception.Code);
    }

    private static Dictionary<string, object?> ApiDraft(string identity) => new()
    {
        ["name"] = "Escalate new work",
        ["description"] = "Notify when new work opens",
        ["trigger"] = new Dictionary<string, object?>
        {
            ["kind"] = "event",
            ["eventType"] = "work_item.created",
            ["source"] = "internal",
        },
        ["conditions"] = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["path"] = "event.payload.state",
                ["operator"] = "==",
                ["value"] = "open",
            },
        },
        ["actions"] = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["kind"] = "event.emit",
                ["target"] = new Dictionary<string, object?>(),
                ["fields"] = EmitFields(),
            },
        },
        ["automationIdentityId"] = identity,
    };

    private static async Task<long> OperationsAuditCountAsync(HttpClient client)
    {
        using var response = await client.GetAsync(
            "/api/audit/events?category=operations&limit=200");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("items").GetArrayLength();
    }

    private static async Task<(long Events, long Timeline, long Outbox)> TableCountsAsync(
        string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "operations.db");
        using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        async Task<long> CountAsync(string table)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table};";
            return (long)(await command.ExecuteScalarAsync())!;
        }

        return (
            await CountAsync("business_events"),
            await CountAsync("operation_timeline"),
            await CountAsync("operations_outbox"));
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        string? ifMatch = null,
        string? csrf = null)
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

        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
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
        return await SendAsync(
            client, method, path, body, idempotencyKey, csrf: csrf);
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
                "storyforge-operations-rules-" + Guid.NewGuid().ToString("N"));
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
