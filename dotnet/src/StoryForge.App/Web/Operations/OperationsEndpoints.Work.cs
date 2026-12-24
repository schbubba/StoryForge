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
    private static void MapWork(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/timeline", (HttpContext context) =>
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
                var page = store.ListOrganizationTimelinePage(
                    scope.OrganizationId,
                    OperationsRequestValues.QueryIntOrDefault(query["limit"].ToString(), 50, "limit"),
                    ParseQueryCursor(query["cursor"].ToString()),
                    NullIfBlank(query["operationId"].ToString()));
                return OperationsEndpointSupport.Json(new
                {
                    items = page.Items.Select(OperationsDtoMapper.Timeline).ToArray(),
                    nextCursor = page.NextCursor,
                });
            });
        });
        MapTeams(group, store, rbac);
        MapQueues(group, store, rbac);
        MapWorkItemCore(group, store, rbac, audit);
        MapWorkItemAssignment(group, store, rbac, audit);
        MapWorkItemDetails(group, store, rbac, audit);
    }

    private static void MapTeams(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/teams", (HttpContext context) =>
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
                var items = store.ListTeams(
                    scope.OrganizationId,
                    query["status"].ToString(),
                    OperationsRequestValues.QueryIntOrDefault(query["limit"].ToString(), 100, "limit"),
                    OperationsRequestValues.QueryIntOrDefault(query["offset"].ToString(), 0, "offset"));
                return OperationsEndpointSupport.Json(new
                {
                    items = items.Select(OperationsWorkDtoMapper.Team).ToArray(),
                });
            });
        });

        group.MapPost("/teams", async (HttpContext context) =>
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
                var result = store.CreateTeam(
                    scope.OrganizationId,
                    OperationsEndpointSupport.OptionalString(body, "name"),
                    OperationsEndpointSupport.OptionalString(body, "description"),
                    members,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                var dto = OperationsWorkDtoMapper.Team(result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    dto.TeamId,
                    dto.UpdatedAt);
                var location = $"{RoutePrefix}/teams/{dto.TeamId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(dto),
                    location,
                    dto.TeamId);
                return OperationsEndpointSupport.Json(dto, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/teams/{teamId}", (string teamId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var team = store.GetTeam(scope.OrganizationId, teamId);
                if (team is null)
                {
                    return OperationsProblems.NotFound(context, "team", teamId);
                }

                var dto = OperationsWorkDtoMapper.Team(team);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    dto.TeamId,
                    dto.UpdatedAt);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapPatch("/teams/{teamId}", async (string teamId, HttpContext context) =>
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
                var current = store.GetTeam(scope.OrganizationId, teamId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "team", teamId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        current.TeamId,
                        current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var members = OptionalStringList(body, "memberUserIds", out var membersSpecified);
                ValidateMemberUsers(rbac, scope, members);
                var result = store.UpdateTeam(
                    scope.OrganizationId,
                    teamId,
                    OperationsEndpointSupport.OptionalString(body, "name"),
                    OperationsRequestValues.PatchText(body, "description"),
                    members,
                    membersSpecified,
                    expected,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "team", teamId);
                }

                var dto = OperationsWorkDtoMapper.Team(result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    dto.TeamId,
                    dto.UpdatedAt);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapDelete("/teams/{teamId}", (string teamId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkAssign,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetTeam(scope.OrganizationId, teamId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "team", teamId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        current.TeamId,
                        current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var result = store.DisableTeam(
                    scope.OrganizationId,
                    teamId,
                    expected,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "team", teamId);
                }

                return Results.NoContent();
            });
        });
    }
}
