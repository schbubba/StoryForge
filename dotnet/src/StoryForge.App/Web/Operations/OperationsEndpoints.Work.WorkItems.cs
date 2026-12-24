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
    private static void MapWorkItemCore(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/work-items", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var query = context.Request.Query;
                var status = query["status"].ToString();
                if (string.IsNullOrWhiteSpace(status))
                {
                    status = query["state"].ToString();
                }

                var filter = new WorkItemFilter(
                    QueueId: NullIfBlank(query["queueId"].ToString()),
                    AssigneeType: NullIfBlank(query["assigneeType"].ToString()),
                    AssigneeId: NullIfBlank(query["assigneeId"].ToString()),
                    Status: NullIfBlank(status),
                    OperationId: NullIfBlank(query["operationId"].ToString()),
                    DueBefore: OperationsRequestValues.OptionalQueryTimestamp(query["dueBefore"].ToString(), "dueBefore"),
                    DueAfter: OperationsRequestValues.OptionalQueryTimestamp(query["dueAfter"].ToString(), "dueAfter"),
                    Limit: OperationsRequestValues.QueryIntOrDefault(query["limit"].ToString(), 100, "limit"),
                    Offset: OperationsRequestValues.QueryIntOrDefault(query["offset"].ToString(), 0, "offset"));
                var items = store.ListWorkItems(scope.OrganizationId, filter)
                    .Select(item => ToWorkItemDto(store, scope, item))
                    .ToArray();
                return OperationsEndpointSupport.Json(new { items });
            });
        });

        group.MapPost("/work-items", async (HttpContext context) =>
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var operationId = OperationsEndpointSupport.OptionalString(body, "operationId");
                if (operationId is not null
                    && store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var queueId = OperationsEndpointSupport.OptionalString(body, "queueId");
                if (queueId is not null
                    && store.GetQueue(scope.OrganizationId, queueId) is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                var input = new WorkItemCreateInput(
                    OperationsEndpointSupport.OptionalString(body, "kind"),
                    OperationsEndpointSupport.OptionalString(body, "title"),
                    OperationsEndpointSupport.OptionalString(body, "description"),
                    OperationsEndpointSupport.OptionalString(body, "priority"),
                    operationId,
                    queueId,
                    OperationsRequestValues.OptionalBodyTimestamp(body, "dueAt"),
                    OptionalStringList(body, "completionCriteria", out _),
                    OptionalStringList(body, "dependsOnWorkItemIds", out _));
                if (input.DependsOnWorkItemIds is { } dependencyIds)
                {
                    foreach (var dependencyId in dependencyIds)
                    {
                        if (store.GetWorkItem(scope.OrganizationId, dependencyId) is null)
                        {
                            return OperationsProblems.NotFound(
                                context,
                                "work_item",
                                dependencyId);
                        }
                    }
                }

                if (audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                var result = store.CreateWorkItem(
                    scope.OrganizationId,
                    input,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", "unknown");
                }

                var current = result.Current;
                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = current.WorkItemId,
                    ["kind"] = current.Kind,
                    ["state"] = current.Status,
                };
                if (current.OperationId is not null)
                {
                    metadata["operationId"] = current.OperationId;
                }

                if (current.QueueId is not null)
                {
                    metadata["queueId"] = current.QueueId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.WorkItemCreated,
                        scope.OrganizationId,
                        "create",
                        "work_item",
                        current.WorkItemId,
                        metadata),
                    rollback: () => store.DeleteWorkItemForRollback(
                        scope.OrganizationId,
                        current.WorkItemId));
                var dto = ToWorkItemDto(store, scope, current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                var location = $"{RoutePrefix}/work-items/{dto.WorkItemId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(dto),
                    location,
                    dto.WorkItemId);
                return OperationsEndpointSupport.Json(dto, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/work-items/{workItemId}", (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var item = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (item is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var dto = ToWorkItemDto(store, scope, item);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPatch("/work-items/{workItemId}", async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkWrite,
                    out var scope, out var error))
            {
                return error!;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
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

                var expectedVersion = OperationsEndpointSupport.OptionalInt(
                    body,
                    "expectedVersion") ?? headerVersion;
                var queueId = PatchNullableIdentifier(body, "queueId", out var queueSpecified);
                if (queueSpecified && queueId is not null
                    && store.GetQueue(scope.OrganizationId, queueId) is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                var dueSpecified = TryPatchDateTime(body, "dueAt", out var dueAt);
                var criteria = OptionalStringList(body, "completionCriteria", out _);
                var dependencies = OptionalStringList(
                    body,
                    "dependsOnWorkItemIds",
                    out var dependenciesSpecified);
                if (dependenciesSpecified && dependencies is not null)
                {
                    foreach (var dependencyId in dependencies)
                    {
                        if (store.GetWorkItem(scope.OrganizationId, dependencyId) is null)
                        {
                            return OperationsProblems.NotFound(
                                context,
                                "work_item",
                                dependencyId);
                        }
                    }
                }

                var input = new WorkItemUpdateInput(
                    OperationsEndpointSupport.OptionalString(body, "kind"),
                    OperationsEndpointSupport.OptionalString(body, "title"),
                    OperationsRequestValues.PatchText(body, "description"),
                    OperationsEndpointSupport.OptionalString(body, "priority"),
                    queueId,
                    queueSpecified,
                    dueAt,
                    dueSpecified,
                    criteria,
                    dependencies,
                    dependenciesSpecified);
                var result = store.UpdateWorkItem(
                    scope.OrganizationId,
                    workItemId,
                    input,
                    null,
                    expectedVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var dto = ToWorkItemDto(store, scope, result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPost("/work-items/{workItemId}/transition",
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

                var targetStatus = OperationsEndpointSupport.OptionalString(body, "status")
                    ?? OperationsEndpointSupport.OptionalString(body, "state");
                if (string.Equals(
                        targetStatus?.Trim(),
                        WorkItemStates.Open,
                        StringComparison.OrdinalIgnoreCase)
                    && current.AssigneeType is not null
                    && !rbac.HasAnyPermission(scope.Principal, RbacPermissions.OperationsWorkAssign))
                {
                    return OperationsProblems.Forbidden(context);
                }

                var result = store.TransitionWorkItem(
                    scope.OrganizationId,
                    workItemId,
                    targetStatus,
                    OperationsEndpointSupport.OptionalString(body, "blockedReasonCode"),
                    null,
                    OperationsEndpointSupport.OptionalInt(body, "expectedVersion") ?? headerVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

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
