using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapTriggerRuntime(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapPatch("/triggers/{triggerId}", async (string triggerId, HttpContext context) =>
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
                if (body.ValueKind != JsonValueKind.Object)
                {
                    throw TriggerInvalid("Request body must be a JSON object.");
                }

                string? policy = null;
                int? limit = null;
                int? attempts = null;
                int? baseSeconds = null;
                var supplied = 0;
                foreach (var property in body.EnumerateObject())
                {
                    switch (property.Name)
                    {
                        case "catchUpPolicy":
                            if (property.Value.ValueKind != JsonValueKind.String)
                            {
                                throw TriggerInvalid("catchUpPolicy must be a string.");
                            }

                            policy = property.Value.GetString();
                            supplied++;
                            break;
                        case "catchUpLimit":
                        case "retryMaxAttempts":
                        case "retryBaseSeconds":
                            if (property.Value.ValueKind != JsonValueKind.Number
                                || !property.Value.TryGetInt32(out var integer))
                            {
                                throw TriggerInvalid($"{property.Name} must be an integer.");
                            }

                            if (property.Name == "catchUpLimit")
                            {
                                limit = integer;
                            }
                            else if (property.Name == "retryMaxAttempts")
                            {
                                attempts = integer;
                            }
                            else
                            {
                                baseSeconds = integer;
                            }

                            supplied++;
                            break;
                        default:
                            throw TriggerInvalid(
                                $"Property '{property.Name}' is not allowed.");
                    }
                }

                if (supplied == 0)
                {
                    throw TriggerInvalid("Provide at least one runtime setting.");
                }

                var current = store.GetTrigger(scope.OrganizationId, triggerId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "trigger", triggerId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.TriggerId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var updated = store.SetTriggerRuntimeSettings(
                    scope.OrganizationId,
                    triggerId,
                    new TriggerRuntimeSettingsInput(policy, limit, attempts, baseSeconds),
                    expected,
                    now);
                if (updated is null)
                {
                    return OperationsProblems.NotFound(context, "trigger", triggerId);
                }

                var changed = new List<string>();
                if (!string.Equals(current.CatchUpPolicy, updated.CatchUpPolicy, StringComparison.Ordinal))
                {
                    changed.Add("catchUpPolicy");
                }

                if (current.CatchUpLimit != updated.CatchUpLimit)
                {
                    changed.Add("catchUpLimit");
                }

                if (current.RetryMaxAttempts != updated.RetryMaxAttempts)
                {
                    changed.Add("retryMaxAttempts");
                }

                if (current.RetryBaseSeconds != updated.RetryBaseSeconds)
                {
                    changed.Add("retryBaseSeconds");
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.TriggerChanged,
                        scope.OrganizationId,
                        "update",
                        "trigger",
                        triggerId,
                        new Dictionary<string, object?>
                        {
                            ["triggerId"] = updated.TriggerId,
                            ["ruleId"] = updated.RuleId,
                            ["version"] = updated.RuleVersion,
                            ["triggerKind"] = updated.Kind,
                            ["changedFields"] = changed.ToArray(),
                            ["priorState"] = current.Status,
                            ["newState"] = updated.Status,
                        }),
                    rollback: () => store.RestoreTriggerRuntimeState(
                        scope.OrganizationId, triggerId, current));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    updated.TriggerId, updated.UpdatedAt);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(updated),
                    resourceId: triggerId);
                return OperationsEndpointSupport.Json(updated);
            });
        });

        group.MapPost("/triggers/{triggerId}/retry",
            async (string triggerId, HttpContext context) =>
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
                    var current = store.GetTrigger(scope.OrganizationId, triggerId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "trigger", triggerId);
                    }

                    if (!string.Equals(current.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
                    {
                        throw TriggerInvalid("Only a time trigger can be retried.");
                    }

                    if (!string.Equals(
                            current.Status, TriggerStatuses.Failed, StringComparison.Ordinal))
                    {
                        throw new OperationsValidationException(
                            "Only a failed time trigger can be retried.",
                            "operations.trigger-not-retryable");
                    }

                    if (OperationsEndpointSupport.CheckIfMatch(
                            context, current.TriggerId, current.UpdatedAt,
                            out _) is { } precondition)
                    {
                        return precondition;
                    }

                    if (audit.Preflight() is { } unavailable)
                    {
                        return unavailable;
                    }

                    var now = DateTimeOffset.UtcNow;
                    var updated = store.RetryTimeTrigger(scope.OrganizationId, triggerId, now)
                        ?? throw new OperationsConflictException(
                            "The trigger could not be retried.");
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.TriggerChanged,
                            scope.OrganizationId,
                            "retry",
                            "trigger",
                            triggerId,
                            new Dictionary<string, object?>
                            {
                                ["triggerId"] = updated.TriggerId,
                                ["ruleId"] = updated.RuleId,
                                ["version"] = updated.RuleVersion,
                                ["triggerKind"] = updated.Kind,
                                ["changedFields"] = new[] { "retry" },
                                ["priorState"] = current.Status,
                                ["newState"] = updated.Status,
                            }),
                        rollback: () => store.RestoreTriggerRuntimeState(
                            scope.OrganizationId, triggerId, current));
                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        updated.TriggerId, updated.UpdatedAt);
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status200OK,
                        OperationsEndpointSupport.Serialize(updated),
                        resourceId: triggerId);
                    return OperationsEndpointSupport.Json(updated);
                });
            });
    }

    private static OperationsValidationException TriggerInvalid(string message) =>
        new(message, "operations.trigger-invalid");
}
