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
