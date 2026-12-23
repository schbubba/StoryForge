using System.Globalization;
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
    private static void MapWorkItemAssignment(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapPost("/work-items/{workItemId}/assign",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkAssign,
                    out var scope, out var error))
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

            return ExecuteWorkItem(context, store, scope, workItemId, () =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                {
                    return precondition;
                }

                var assigneeType = OperationsEndpointSupport.OptionalString(body, "assigneeType");
                var assigneeId = OperationsEndpointSupport.OptionalString(body, "assigneeId");
                if (ValidateAssignee(context, rbac, store, scope, assigneeType, assigneeId) is { } assigneeError)
                {
                    return assigneeError;
                }

                if (audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                var result = store.AssignWorkItem(
                    scope.OrganizationId,
                    workItemId,
                    assigneeType,
                    assigneeId,
                    null,
                    OperationsEndpointSupport.OptionalInt(body, "expectedVersion") ?? headerVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = workItemId,
                    ["assigneeType"] = result.Current.AssigneeType!,
                    ["assigneeId"] = result.Current.AssigneeId!,
                    ["priorState"] = result.Previous.Status,
                    ["newState"] = result.Current.Status,
                };
                if (result.Current.OperationId is not null)
                {
                    metadata["operationId"] = result.Current.OperationId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.WorkItemAssigned,
                        scope.OrganizationId,
                        "assign",
                        "work_item",
                        workItemId,
                        metadata),
                    rollback: () => store.RestoreWorkItem(
                        result.Previous,
                        result.TimelineId,
                        result.EventId));
                var dto = ToWorkItemDto(store, scope, result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(dto),
                    resourceId: dto.WorkItemId);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPost("/work-items/{workItemId}/reassign",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkAssign,
                    out var scope, out var error))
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

            return ExecuteWorkItem(context, store, scope, workItemId, () =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                {
                    return precondition;
                }

                var assigneeType = OperationsEndpointSupport.OptionalString(body, "assigneeType");
                var assigneeId = OperationsEndpointSupport.OptionalString(body, "assigneeId");
                if (ValidateAssignee(context, rbac, store, scope, assigneeType, assigneeId) is { } assigneeError)
                {
                    return assigneeError;
                }

                if (audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                var result = store.ReassignWorkItem(
                    scope.OrganizationId,
                    workItemId,
                    assigneeType,
                    assigneeId,
                    null,
                    OperationsEndpointSupport.OptionalInt(body, "expectedVersion") ?? headerVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = workItemId,
                    ["assigneeType"] = result.Current.AssigneeType!,
                    ["assigneeId"] = result.Current.AssigneeId!,
                    ["state"] = result.Current.Status,
                };
                if (result.Current.OperationId is not null)
                {
                    metadata["operationId"] = result.Current.OperationId;
                }

                if (result.Previous.AssigneeType is not null)
                {
                    metadata["priorAssigneeType"] = result.Previous.AssigneeType;
                }

                if (result.Previous.AssigneeId is not null)
                {
                    metadata["priorAssigneeId"] = result.Previous.AssigneeId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.WorkItemReassigned,
                        scope.OrganizationId,
                        "reassign",
                        "work_item",
                        workItemId,
                        metadata),
                    rollback: () => store.RestoreWorkItem(
                        result.Previous,
                        result.TimelineId,
                        result.EventId));
                var dto = ToWorkItemDto(store, scope, result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(dto),
                    resourceId: dto.WorkItemId);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPost("/work-items/{workItemId}/complete",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkWrite,
                    out var scope, out var error))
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

            return ExecuteWorkItem(context, store, scope, workItemId, () =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                var result = store.CompleteWorkItem(
                    scope.OrganizationId,
                    workItemId,
                    null,
                    OperationsEndpointSupport.OptionalInt(body, "expectedVersion") ?? headerVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = workItemId,
                    ["criteriaKinds"] = result.Current.CompletionCriteria,
                    ["state"] = result.Current.Status,
                };
                if (result.Current.OperationId is not null)
                {
                    metadata["operationId"] = result.Current.OperationId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.WorkItemCompleted,
                        scope.OrganizationId,
                        "complete",
                        "work_item",
                        workItemId,
                        metadata),
                    rollback: () => store.RestoreWorkItem(
                        result.Previous,
                        result.TimelineId,
                        result.EventId));
                var dto = ToWorkItemDto(store, scope, result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(dto),
                    resourceId: dto.WorkItemId);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPost("/work-items/{workItemId}/cancel",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkWrite,
                    out var scope, out var error))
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

            return ExecuteWorkItem(context, store, scope, workItemId, () =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                var result = store.CancelWorkItem(
                    scope.OrganizationId,
                    workItemId,
                    OperationsEndpointSupport.OptionalString(body, "reasonCode"),
                    null,
                    OperationsEndpointSupport.OptionalInt(body, "expectedVersion") ?? headerVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = workItemId,
                    ["priorState"] = result.Previous.Status,
                    ["reasonCode"] = result.Current.CancellationReasonCode!,
                };
                if (result.Current.OperationId is not null)
                {
                    metadata["operationId"] = result.Current.OperationId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.WorkItemCancelled,
                        scope.OrganizationId,
                        "cancel",
                        "work_item",
                        workItemId,
                        metadata),
                    rollback: () => store.RestoreWorkItem(
                        result.Previous,
                        result.TimelineId,
                        result.EventId));
                var dto = ToWorkItemDto(store, scope, result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(dto),
                    resourceId: dto.WorkItemId);
                return OperationsEndpointSupport.Json(dto);
            });
        });
    }
}
