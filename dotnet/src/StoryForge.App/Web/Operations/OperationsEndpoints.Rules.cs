using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapRules(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        group.MapGet("/rules", (string? status, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var items = store.ListRules(scope.OrganizationId, status);
                return OperationsEndpointSupport.Json(new { items });
            });
        });

        group.MapPost("/rules", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
            {
                return replay;
            }

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return ExecuteRule(context, () =>
            {
                var draft = RuleJson.ParseDraft(body);
                var normalized = store.ValidateRuleDraft(scope.OrganizationId, draft);
                ValidateRuleReferences(
                    scope, normalized, store, rbac, resolver, workflowCatalog);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var created = store.CreateRule(
                    scope.OrganizationId,
                    draft,
                    scope.Principal.IsUser ? scope.Principal.Id : null,
                    now);
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.RulePublished,
                        scope.OrganizationId,
                        "publish",
                        "rule",
                        created.RuleId,
                        new Dictionary<string, object?>
                        {
                            ["ruleId"] = created.RuleId,
                            ["version"] = created.Version,
                            ["triggerKind"] = created.Trigger.Kind,
                            ["actionKinds"] = created.Actions.Select(action => action.Kind).ToArray(),
                            ["automationIdentityId"] = created.AutomationIdentityId,
                        }),
                    rollback: () => store.RollbackRuleCreation(
                        scope.OrganizationId, created.RuleId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.RuleId, created.UpdatedAt);
                var location = $"{RoutePrefix}/rules/{created.RuleId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(created),
                    location,
                    created.RuleId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapPost("/rules/validate", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return ExecuteRule(context, () =>
            {
                var draft = RuleJson.ParseDraft(body);
                var normalized = store.ValidateRuleDraft(scope.OrganizationId, draft);
                ValidateRuleReferences(
                    scope, normalized, store, rbac, resolver, workflowCatalog);
                return OperationsEndpointSupport.Json(new { valid = true, rule = normalized });
            });
        });

        group.MapGet("/rules/{ruleId}", (string ruleId, int? version, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var rule = store.GetRule(scope.OrganizationId, ruleId, version);
                if (rule is null)
                {
                    return OperationsProblems.NotFound(context, "rule", ruleId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    rule.RuleId, rule.UpdatedAt);
                return OperationsEndpointSupport.Json(rule);
            });
        });

        group.MapPost("/rules/{ruleId}/versions",
            async (string ruleId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRulesManage,
                        out var scope, out var error, humanOnly: true))
                {
                    return error!;
                }

                if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
                if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
                {
                    return replay;
                }

                if (!OperationsEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                return ExecuteRule(context, () =>
                {
                    var current = store.GetRule(scope.OrganizationId, ruleId, null);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "rule", ruleId);
                    }

                    var draft = RuleJson.ParseDraft(body);
                    var normalized = store.ValidateRuleDraft(scope.OrganizationId, draft);
                    ValidateRuleReferences(
                        scope, normalized, store, rbac, resolver, workflowCatalog);
                    if (OperationsEndpointSupport.CheckIfMatch(
                            context, current.RuleId, current.UpdatedAt,
                            out var expected) is { } precondition)
                    {
                        return precondition;
                    }

                    if (audit.Preflight() is { } unavailable)
                    {
                        return unavailable;
                    }

                    var now = DateTimeOffset.UtcNow;
                    var created = store.CreateRuleVersion(
                        scope.OrganizationId, ruleId, draft, expected, now);
                    if (created is null)
                    {
                        return OperationsProblems.NotFound(context, "rule", ruleId);
                    }

                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.RulePublished,
                            scope.OrganizationId,
                            "publish",
                            "rule",
                            created.RuleId,
                            new Dictionary<string, object?>
                            {
                                ["ruleId"] = created.RuleId,
                                ["version"] = created.Version,
                                ["triggerKind"] = created.Trigger.Kind,
                                ["actionKinds"] = created.Actions
                                    .Select(action => action.Kind).ToArray(),
                                ["automationIdentityId"] = created.AutomationIdentityId,
                            }),
                        rollback: () => store.RollbackRuleVersion(
                            scope.OrganizationId,
                            ruleId,
                            created.Version,
                            current.CurrentVersion,
                            current.Name,
                            current.Description,
                            current.UpdatedAt));
                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        created.RuleId, created.UpdatedAt);
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status201Created,
                        OperationsEndpointSupport.Serialize(created),
                        $"{RoutePrefix}/rules/{created.RuleId}?version={created.Version}",
                        created.RuleId);
                    return OperationsEndpointSupport.Json(
                        created, StatusCodes.Status201Created);
                });
            });

        group.MapPost("/rules/{ruleId}/versions/{version:int}/validate",
            (string ruleId, int version, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRulesManage,
                        out var scope, out var error, humanOnly: true))
                {
                    return error!;
                }

                return ExecuteRule(context, () =>
                {
                    var rule = store.GetRule(scope.OrganizationId, ruleId, version);
                    if (rule is null)
                    {
                        return OperationsProblems.NotFound(
                            context, "rule version", $"{ruleId}@{version}");
                    }

                    var draft = new RuleDraft(
                        rule.Name,
                        rule.Description,
                        rule.Trigger.Definition,
                        rule.Conditions,
                        rule.Actions,
                        rule.AutomationIdentityId,
                        rule.CatalogueVersion);
                    var normalized = store.ValidateRuleDraft(scope.OrganizationId, draft);
                    ValidateRuleReferences(
                        scope, normalized, store, rbac, resolver, workflowCatalog);
                    return OperationsEndpointSupport.Json(new { valid = true, rule = normalized });
                });
            });

        group.MapPost("/rules/{ruleId}/enable",
            (string ruleId, HttpContext context) =>
                SetRuleEnabled(ruleId, true, context, store, rbac, audit));

        group.MapPost("/rules/{ruleId}/disable",
            (string ruleId, HttpContext context) =>
                SetRuleEnabled(ruleId, false, context, store, rbac, audit));

        group.MapPost("/rules/{ruleId}/test",
            async (string ruleId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRulesManage,
                        out var scope, out var error, humanOnly: true))
                {
                    return error!;
                }

                var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
                if (!OperationsEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                return ExecuteRule(context, () =>
                {
                    var (version, sampleElement, evaluationNow) = ParseDryRunRequest(body);
                    var rule = store.GetRule(scope.OrganizationId, ruleId, version);
                    if (rule is null)
                    {
                        if (store.GetRule(scope.OrganizationId, ruleId, null) is null)
                        {
                            return OperationsProblems.NotFound(context, "rule", ruleId);
                        }

                        return OperationsProblems.NotFound(
                            context, "rule version", version?.ToString(CultureInfo.InvariantCulture) ?? ruleId);
                    }

                    var sample = RuleJson.ParseSampleEvent(sampleElement);
                    var result = store.DryRunRule(
                        scope.OrganizationId,
                        ruleId,
                        version,
                        sample,
                        evaluationNow,
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "rule", ruleId);
                    }

                    return OperationsEndpointSupport.Json(result);
                });
            });

        group.MapGet("/triggers", (string? ruleId, string? kind, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var items = store.ListTriggers(scope.OrganizationId, ruleId, kind);
                return OperationsEndpointSupport.Json(new { items });
            });
        });

        group.MapGet("/triggers/{triggerId}", (string triggerId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var trigger = store.GetTrigger(scope.OrganizationId, triggerId);
                if (trigger is null)
                {
                    return OperationsProblems.NotFound(context, "trigger", triggerId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    trigger.TriggerId, trigger.UpdatedAt);
                return OperationsEndpointSupport.Json(trigger);
            });
        });
    }

    private static async Task<IResult> SetRuleEnabled(
        string ruleId,
        bool enabled,
        HttpContext context,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsRulesManage,
                out var scope, out var error, humanOnly: true))
        {
            return error!;
        }

        if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
        {
            return keyError;
        }

        var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
        if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
        {
            return replay;
        }

        if (!OperationsEndpointSupport.TryParseObject(
                context, bodyBytes, allowEmpty: true, out _, out var parseError))
        {
            return parseError!;
        }

        return ExecuteRule(context, () =>
        {
            var current = store.GetRule(scope.OrganizationId, ruleId, null);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "rule", ruleId);
            }

            if (OperationsEndpointSupport.CheckIfMatch(
                    context, current.RuleId, current.UpdatedAt,
                    out var expected) is { } precondition)
            {
                return precondition;
            }

            if (enabled)
            {
                RuleAutomationPolicy.EnsureRuleCanEnable(
                    store, rbac, scope.OrganizationId, current);
            }

            if (audit.Preflight() is { } unavailable)
            {
                return unavailable;
            }

            var now = DateTimeOffset.UtcNow;
            var updated = store.SetRuleStatus(
                scope.OrganizationId, ruleId, enabled, expected, now);
            if (updated is null)
            {
                return OperationsProblems.NotFound(context, "rule", ruleId);
            }

            var auditEvent = enabled
                ? new OperationsAuditEvent(
                    OperationsAuditEvents.RuleEnabled,
                    scope.OrganizationId,
                    "enable",
                    "rule",
                    ruleId,
                    new Dictionary<string, object?>
                    {
                        ["ruleId"] = ruleId,
                        ["version"] = updated.CurrentVersion,
                        ["automationIdentityId"] = updated.AutomationIdentityId,
                        ["state"] = "enabled",
                    })
                : new OperationsAuditEvent(
                    OperationsAuditEvents.RuleDisabled,
                    scope.OrganizationId,
                    "disable",
                    "rule",
                    ruleId,
                    new Dictionary<string, object?>
                    {
                        ["ruleId"] = ruleId,
                        ["version"] = updated.CurrentVersion,
                        ["priorState"] = current.Status,
                        ["newState"] = "disabled",
                    });
            audit.RecordMandatory(
                context,
                auditEvent,
                rollback: () => store.RollbackRuleStatus(
                    scope.OrganizationId, ruleId, current.Status, current.UpdatedAt));
            context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                updated.RuleId, updated.UpdatedAt);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(updated),
                resourceId: ruleId);
            return OperationsEndpointSupport.Json(updated);
        });
    }

    private static (int? Version, JsonElement SampleEvent, DateTimeOffset? EvaluationNow)
        ParseDryRunRequest(JsonElement body)
    {
        int? version = null;
        JsonElement? sampleEvent = null;
        DateTimeOffset? evaluationNow = null;
        foreach (var property in body.EnumerateObject())
        {
            switch (property.Name)
            {
                case "version":
                    if (property.Value.ValueKind == JsonValueKind.Null)
                    {
                        version = null;
                    }
                    else if (property.Value.ValueKind == JsonValueKind.Number
                        && property.Value.TryGetInt32(out var parsed)
                        && parsed > 0)
                    {
                        version = parsed;
                    }
                    else
                    {
                        throw new OperationsValidationException(
                            "version must be a positive integer.");
                    }

                    break;
                case "sampleEvent":
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        throw new OperationsValidationException(
                            "sampleEvent must be a JSON object.");
                    }

                    sampleEvent = property.Value.Clone();
                    break;
                case "evaluationNow":
                    if (property.Value.ValueKind == JsonValueKind.Null)
                    {
                        evaluationNow = null;
                    }
                    else if (property.Value.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(
                            property.Value.GetString(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                            out var parsedNow))
                    {
                        evaluationNow = parsedNow;
                    }
                    else
                    {
                        throw new OperationsValidationException(
                            "evaluationNow must be an ISO 8601 timestamp.");
                    }

                    break;
                default:
                    throw new OperationsValidationException(
                        $"Request member '{property.Name}' is not allowed.");
            }
        }

        if (sampleEvent is null)
        {
            throw new OperationsValidationException("sampleEvent is required.");
        }

        return (version, sampleEvent.Value, evaluationNow);
    }

    private static void ValidateRuleReferences(
        OperationsScope scope,
        RuleRecord rule,
        OperationsStore store,
        RbacService rbac,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        var identity = rbac.Store.GetServiceIdentity(
            scope.OrganizationId, rule.AutomationIdentityId);
        if (identity is null
            || !string.Equals(identity.Status, "active", StringComparison.Ordinal))
        {
            throw RuleInvalid(
                "automationIdentityId must reference an active service identity in the organization.");
        }

        if (rbac.Store.GetAgentIdForServiceIdentity(identity.ServiceIdentityId) is not null)
        {
            throw RuleInvalid(
                "automationIdentityId must reference a service identity that is not an agent.");
        }

        if (identity.OrganizationRoles.Any(role =>
                string.Equals(role, RbacRoles.Owner, StringComparison.Ordinal)
                || string.Equals(role, RbacRoles.Administrator, StringComparison.Ordinal)))
        {
            throw RuleInvalid(
                "The automation service identity cannot hold an Owner or Administrator role.");
        }

        for (var index = 0; index < rule.Actions.Count; index++)
        {
            var action = rule.Actions[index];
            ValidateActionReferences(
                scope,
                index,
                action,
                rule.AutomationIdentityId,
                store,
                rbac,
                resolver,
                workflowCatalog);
        }
    }

    private static void ValidateActionReferences(
        OperationsScope scope,
        int index,
        RuleActionDefinition action,
        string automationIdentityId,
        OperationsStore store,
        RbacService rbac,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        var targetTypes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["operationId"] = "operation",
            ["workItemId"] = "work_item",
            ["recordId"] = "record",
            ["commitmentId"] = "commitment",
            ["queueId"] = "queue",
        };
        foreach (var (key, type) in targetTypes)
        {
            var literal = LiteralMapping(action.Target, key);
            if (literal is null)
            {
                continue;
            }

            var id = RuleDefinitionValidator.LiteralString(
                literal.Value, $"actions[{index}].target.{key}");
            if (!store.RuleTargetExists(scope.OrganizationId, type, id))
            {
                throw RuleInvalid(
                    $"actions[{index}].target.{key} references a {type} "
                    + "that does not exist in the organization.");
            }
        }

        var targetState = LiteralMapping(action.Fields, "targetState") is { } stateValue
            ? RuleDefinitionValidator.LiteralString(
                stateValue, $"actions[{index}].fields.targetState")
            : null;
        if (string.Equals(action.Kind, "operation.transition", StringComparison.Ordinal))
        {
            var operationLiteral = LiteralMapping(action.Target, "operationId");
            if (operationLiteral is not null && targetState is not null)
            {
                var operationId = RuleDefinitionValidator.LiteralString(
                    operationLiteral.Value, $"actions[{index}].target.operationId");
                if (!store.RuleOperationTransitionAllowed(
                        scope.OrganizationId, operationId, targetState))
                {
                    throw RuleInvalid(
                        $"actions[{index}].fields.targetState '{targetState}' is not "
                        + "an allowed transition for the operation.");
                }
            }
        }

        if (string.Equals(action.Kind, "record.transition", StringComparison.Ordinal))
        {
            var recordLiteral = LiteralMapping(action.Target, "recordId");
            if (recordLiteral is not null && targetState is not null)
            {
                var recordId = RuleDefinitionValidator.LiteralString(
                    recordLiteral.Value, $"actions[{index}].target.recordId");
                if (!store.RuleRecordTransitionAllowed(
                        scope.OrganizationId, recordId, targetState))
                {
                    throw RuleInvalid(
                        $"actions[{index}].fields.targetState '{targetState}' is not "
                        + "an allowed transition for the record.");
                }
            }
        }

        var assigneeType = LiteralMapping(action.Fields, "assigneeType") is { } typeValue
            ? RuleDefinitionValidator.LiteralString(
                typeValue, $"actions[{index}].fields.assigneeType")
            : null;
        var assigneeId = LiteralMapping(action.Fields, "assigneeId") is { } idValue
            ? RuleDefinitionValidator.LiteralString(
                idValue, $"actions[{index}].fields.assigneeId")
            : null;
        if (assigneeType is not null && assigneeId is not null)
        {
            switch (assigneeType)
            {
                case "person":
                    try
                    {
                        OperationsEndpointSupport.ValidateCoordinator(rbac, scope, assigneeId);
                    }
                    catch (OperationsValidationException exception)
                    {
                        throw RuleInvalid(
                            $"actions[{index}].fields.assigneeId is invalid: {exception.Message}");
                    }

                    break;
                case "team":
                    if (!store.RuleTargetExists(scope.OrganizationId, "team", assigneeId))
                    {
                        throw RuleInvalid(
                            $"actions[{index}].fields.assigneeId references a team "
                            + "that does not exist in the organization.");
                    }

                    break;
                case "queue":
                    if (!store.RuleTargetExists(scope.OrganizationId, "queue", assigneeId))
                    {
                        throw RuleInvalid(
                            $"actions[{index}].fields.assigneeId references a queue "
                            + "that does not exist in the organization.");
                    }

                    break;
            }
        }

        var responsiblePartyId = LiteralMapping(action.Fields, "responsiblePartyId");
        if (responsiblePartyId is not null)
        {
            var partyId = RuleDefinitionValidator.LiteralString(
                responsiblePartyId.Value, $"actions[{index}].fields.responsiblePartyId");
            if (!store.RuleTargetExists(scope.OrganizationId, "party", partyId))
            {
                throw RuleInvalid(
                    $"actions[{index}].fields.responsiblePartyId references a party "
                    + "that does not exist in the organization.");
            }
        }

        if (string.Equals(action.Kind, "workflow.run.request", StringComparison.Ordinal))
        {
            ValidateWorkflowAction(
                scope, index, action, automationIdentityId,
                rbac, resolver, workflowCatalog);
        }

        if (string.Equals(action.Kind, "event.emit", StringComparison.Ordinal))
        {
            var subjectType = LiteralMapping(action.Fields, "subjectType") is { } subjectTypeValue
                ? RuleDefinitionValidator.LiteralString(
                    subjectTypeValue, $"actions[{index}].fields.subjectType")
                : null;
            var subjectId = LiteralMapping(action.Fields, "subjectId") is { } subjectIdValue
                ? RuleDefinitionValidator.LiteralString(
                    subjectIdValue, $"actions[{index}].fields.subjectId")
                : null;
            if (subjectType is not null && subjectId is not null)
            {
                var exists = subjectType switch
                {
                    "operation" => store.RuleTargetExists(
                        scope.OrganizationId, "operation", subjectId),
                    "work_item" => store.RuleTargetExists(
                        scope.OrganizationId, "work_item", subjectId),
                    "commitment" => store.RuleTargetExists(
                        scope.OrganizationId, "commitment", subjectId),
                    "record" => store.RuleTargetExists(
                        scope.OrganizationId, "record", subjectId),
                    "run" => resolver.TargetExists(scope, "run", subjectId),
                    _ => false,
                };
                if (!exists)
                {
                    throw RuleInvalid(
                        $"actions[{index}].fields.subjectId references a {subjectType} "
                        + "that is not visible to the caller.");
                }
            }
        }
    }

    private static void ValidateWorkflowAction(
        OperationsScope scope,
        int index,
        RuleActionDefinition action,
        string automationIdentityId,
        RbacService rbac,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        var projectLiteral = LiteralMapping(action.Target, "projectId");
        var workflowLiteral = LiteralMapping(action.Fields, "workflowId");
        var versionLiteral = LiteralMapping(action.Fields, "workflowVersion");
        if (workflowLiteral is null || versionLiteral is null)
        {
            throw RuleInvalid(
                $"actions[{index}]: workflow.run.request requires literal "
                + "workflowId and workflowVersion values.");
        }

        var projectId = projectLiteral is null
            ? null
            : RuleDefinitionValidator.LiteralString(
                projectLiteral.Value, $"actions[{index}].target.projectId");
        if (projectId is not null)
        {
            if (!resolver.TargetExists(scope, "project", projectId))
            {
                throw RuleInvalid(
                    $"actions[{index}].target.projectId references a project "
                    + "that is not visible to the caller.");
            }

            var identityPrincipal = new RbacPrincipal(
                RbacPrincipal.ServiceType,
                automationIdentityId,
                null,
                scope.OrganizationId);
            if (!rbac.HasProjectPermission(
                    identityPrincipal, projectId, RbacPermissions.WorkflowExecute))
            {
                throw RuleInvalid(
                    $"actions[{index}]: the automation identity lacks workflow.execute "
                    + "permission on the project.");
            }
        }

        var workflowId = RuleDefinitionValidator.LiteralString(
            workflowLiteral.Value, $"actions[{index}].fields.workflowId");
        var workflowVersion = RuleDefinitionValidator.LiteralString(
            versionLiteral.Value, $"actions[{index}].fields.workflowVersion");
        if (workflowCatalog is null)
        {
            throw RuleInvalid(
                "The workflow catalogue is not available to validate "
                + "workflow.run.request.");
        }

        var package = workflowCatalog.FindPackage(
            scope.OrganizationId, workflowId, workflowVersion);
        if (package is null)
        {
            throw RuleInvalid(
                $"actions[{index}]: workflow '{workflowId}' version "
                + $"'{workflowVersion}' is not visible in the organization.");
        }

        var inputNames = package.Inputs
            .Select(input => input.Name)
            .ToHashSet(StringComparer.Ordinal);
        IEnumerable<string> inputKeys = action.Inputs?.Keys ?? Enumerable.Empty<string>();
        foreach (var key in inputKeys)
        {
            if (!inputNames.Contains(key))
            {
                throw RuleInvalid(
                    $"actions[{index}].inputs.{key} is not a declared input "
                    + "of the workflow version.");
            }
        }

        foreach (var input in package.Inputs.Where(input => input.Required))
        {
            if (action.Inputs is null || !action.Inputs.ContainsKey(input.Name))
            {
                throw RuleInvalid(
                    $"actions[{index}].inputs.{input.Name} is required "
                    + "by the workflow version.");
            }
        }
    }

    private static JsonElement? LiteralMapping(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string key)
    {
        if (mappings is null
            || !mappings.TryGetValue(key, out var value)
            || value.ValueKind == JsonValueKind.Object)
        {
            return null;
        }

        return value;
    }

    private static OperationsValidationException RuleInvalid(string message) =>
        new(message, "operations.rule-invalid");

    private static IResult ExecuteRule(HttpContext context, Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (OperationsValidationException exception)
        {
            return OperationsProblems.BadRequest(context, exception.Code, exception.Message);
        }
        catch (Exception exception)
        {
            return OperationsEndpointSupport.Execute(context, () =>
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
                return Results.Empty;
            });
        }
    }
}
