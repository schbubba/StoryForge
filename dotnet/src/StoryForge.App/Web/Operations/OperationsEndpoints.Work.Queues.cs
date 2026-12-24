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
    private static void MapQueues(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/queues", (HttpContext context) =>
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
                var items = store.ListQueues(
                    scope.OrganizationId,
                    query["status"].ToString(),
                    OperationsRequestValues.QueryIntOrDefault(query["limit"].ToString(), 100, "limit"),
                    OperationsRequestValues.QueryIntOrDefault(query["offset"].ToString(), 0, "offset"));
                return OperationsEndpointSupport.Json(new
                {
                    items = items.Select(OperationsWorkDtoMapper.Queue).ToArray(),
                });
            });
        });

        group.MapPost("/queues", async (HttpContext context) =>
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var members = OptionalStringList(body, "memberUserIds", out _);
                ValidateMemberUsers(rbac, scope, members);
                var result = store.CreateQueue(
                    scope.OrganizationId,
                    OperationsEndpointSupport.OptionalString(body, "name"),
                    OperationsEndpointSupport.OptionalString(body, "description"),
                    members,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                var dto = OperationsWorkDtoMapper.Queue(result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    dto.QueueId,
                    dto.UpdatedAt);
                var location = $"{RoutePrefix}/queues/{dto.QueueId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(dto),
                    location,
                    dto.QueueId);
                return OperationsEndpointSupport.Json(dto, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/queues/{queueId}", (string queueId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var queue = store.GetQueue(scope.OrganizationId, queueId);
                if (queue is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                var dto = OperationsWorkDtoMapper.Queue(queue);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    dto.QueueId,
                    dto.UpdatedAt);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPatch("/queues/{queueId}", async (string queueId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkAssign,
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetQueue(scope.OrganizationId, queueId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        current.QueueId,
                        current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var members = OptionalStringList(body, "memberUserIds", out var membersSpecified);
                ValidateMemberUsers(rbac, scope, members);
                var result = store.UpdateQueue(
                    scope.OrganizationId,
                    queueId,
                    OperationsEndpointSupport.OptionalString(body, "name"),
                    OperationsRequestValues.PatchText(body, "description"),
                    members,
                    membersSpecified,
                    expected,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                var dto = OperationsWorkDtoMapper.Queue(result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    dto.QueueId,
                    dto.UpdatedAt);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapDelete("/queues/{queueId}", (string queueId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkAssign,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetQueue(scope.OrganizationId, queueId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        current.QueueId,
                        current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var result = store.DisableQueue(
                    scope.OrganizationId,
                    queueId,
                    expected,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "queue", queueId);
                }

                return Results.NoContent();
            });
        });
    }
}
