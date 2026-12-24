using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapIntegrationActionAdmin(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/integrations/actions", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            var status = context.Request.Query["status"].ToString();
            return OperationsEndpointSupport.Execute(context, () =>
                OperationsEndpointSupport.Json(new
                {
                    items = store.ListActions(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(status) ? null : status,
                        limit: 100),
                }));
        });

        group.MapPost("/integrations/actions", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var input = new IntegrationActionEnqueueInput(
                    OperationsRequestValues.StringValue(body, "connectionId"),
                    OperationsRequestValues.StringValue(body, "operation"),
                    OperationsRequestValues.OptionalString(body, "ruleId"),
                    OperationsRequestValues.StringValue(body, "idempotencyKey") ?? key,
                    OperationsRequestValues.OptionalElement(body, "payload"));
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.EnqueueIntegrationAction(
                    scope.OrganizationId, input, DateTimeOffset.UtcNow);
                var action = result.Action;
                var metadata = new Dictionary<string, object?>
                {
                    ["actionId"] = action.ActionId,
                    ["connectionId"] = action.ConnectionId,
                    ["operation"] = action.Operation,
                    ["idempotencyKey"] = action.IdempotencyKey,
                    ["sourceType"] = action.SourceType,
                    ["sourceId"] = action.SourceId,
                };
                if (action.RuleId is not null)
                {
                    metadata["ruleId"] = action.RuleId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.IntegrationActionQueued,
                        scope.OrganizationId,
                        "queue",
                        "integration_action",
                        action.ActionId,
                        metadata));
                var serialized = OperationsEndpointSupport.Serialize(action);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    result.Created ? StatusCodes.Status202Accepted : StatusCodes.Status200OK,
                    serialized, resourceId: action.ActionId);
                return OperationsEndpointSupport.Json(
                    action,
                    result.Created ? StatusCodes.Status202Accepted : StatusCodes.Status200OK);
            });
        });

        group.MapGet("/integrations/actions/{actionId}",
            (string actionId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var action = store.GetAction(scope.OrganizationId, actionId);
                if (action is null)
                {
                    return OperationsProblems.NotFound(context, "integration_action", actionId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    action.ActionId, action.UpdatedAt);
                return OperationsEndpointSupport.Json(action);
            });
        });

        group.MapPost("/integrations/actions/{actionId}/retry",
            async (string actionId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var action = store.RetryFailedIntegrationAction(
                    scope.OrganizationId, actionId, DateTimeOffset.UtcNow)
                    ?? throw new OperationsNotFoundException("integration_action", actionId);
                var metadata = new Dictionary<string, object?>
                {
                    ["actionId"] = action.ActionId,
                    ["connectionId"] = action.ConnectionId,
                    ["operation"] = action.Operation,
                    ["idempotencyKey"] = action.IdempotencyKey,
                    ["sourceType"] = action.SourceType,
                    ["sourceId"] = action.SourceId,
                };
                if (action.RuleId is not null)
                {
                    metadata["ruleId"] = action.RuleId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.IntegrationActionQueued,
                        scope.OrganizationId,
                        "retry",
                        "integration_action",
                        action.ActionId,
                        metadata));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    action.ActionId, action.UpdatedAt);
                var serialized = OperationsEndpointSupport.Serialize(action);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, serialized, resourceId: action.ActionId);
                return OperationsEndpointSupport.Json(action);
            });
        });

        group.MapPost("/integrations/exceptions/{exceptionId}/resolve",
            async (string exceptionId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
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
                    context, bodyBytes, allowEmpty: true, out var body, out var parseError))
            {
                return parseError!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var resolved = store.ResolveIntegrationException(
                    scope.OrganizationId, exceptionId,
                    OperationsRequestValues.OptionalString(body, "resolutionNote"), DateTimeOffset.UtcNow);
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.IntegrationActionExceptionResolved,
                        scope.OrganizationId,
                        "resolve",
                        "integration_exception",
                        resolved.ExceptionId,
                        new Dictionary<string, object?>
                        {
                            ["exceptionId"] = resolved.ExceptionId,
                            ["actionId"] = resolved.ActionId,
                            ["workItemId"] = resolved.WorkItemId,
                            ["resolutionCode"] = "acknowledged",
                        }));
                var serialized = OperationsEndpointSupport.Serialize(resolved);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, serialized, resourceId: resolved.ExceptionId);
                return OperationsEndpointSupport.Json(resolved);
            });
        });
    }
}
