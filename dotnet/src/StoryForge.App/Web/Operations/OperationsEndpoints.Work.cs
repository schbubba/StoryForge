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
                    ParseQueryInt(query["limit"].ToString(), 50, "limit"),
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
        MapWorkItems(group, store, rbac, audit);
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
                    ParseQueryInt(query["limit"].ToString(), 100, "limit"),
                    ParseQueryInt(query["offset"].ToString(), 0, "offset"));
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
                    PatchText(body, "description"),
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
                    ParseQueryInt(query["limit"].ToString(), 100, "limit"),
                    ParseQueryInt(query["offset"].ToString(), 0, "offset"));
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
                    PatchText(body, "description"),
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

    private static void MapWorkItems(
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
                    DueBefore: ParseQueryDate(query["dueBefore"].ToString(), "dueBefore"),
                    DueAfter: ParseQueryDate(query["dueAfter"].ToString(), "dueAfter"),
                    Limit: ParseQueryInt(query["limit"].ToString(), 100, "limit"),
                    Offset: ParseQueryInt(query["offset"].ToString(), 0, "offset"));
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
                    OptionalDateTime(body, "dueAt"),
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
                    PatchText(body, "description"),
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

        group.MapGet("/work-items/{workItemId}/events",
            (string workItemId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    var items = store.ListWorkItemEvents(scope.OrganizationId, workItemId)
                        .Select(OperationsWorkDtoMapper.Event)
                        .ToArray();
                    return OperationsEndpointSupport.Json(new { items });
                });
            });

        group.MapGet("/work-items/{workItemId}/dependencies",
            (string workItemId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    var items = store.ListWorkItemDependencies(scope.OrganizationId, workItemId)
                        .Select(OperationsWorkDtoMapper.Dependency)
                        .ToArray();
                    return OperationsEndpointSupport.Json(new { items });
                });
            });

        group.MapPost("/work-items/{workItemId}/dependencies",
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

                var dependencyId = OperationsEndpointSupport.OptionalString(body, "dependsOnWorkItemId");
                if (dependencyId is not null
                    && store.GetWorkItem(scope.OrganizationId, dependencyId) is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", dependencyId);
                }

                var result = store.AddWorkItemDependency(
                    scope.OrganizationId,
                    workItemId,
                    dependencyId,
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

        group.MapDelete("/work-items/{workItemId}/dependencies/{dependsOnWorkItemId}",
            (string workItemId, string dependsOnWorkItemId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsWorkWrite,
                        out var scope, out var error))
                {
                    return error!;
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

                    var result = store.RemoveWorkItemDependency(
                        scope.OrganizationId,
                        workItemId,
                        dependsOnWorkItemId,
                        null,
                        headerVersion,
                        OperationsEndpointSupport.Actor(context),
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    return Results.NoContent();
                });
            });

        group.MapGet("/work-items/{workItemId}/decisions",
            (string workItemId, HttpContext context) =>
                ListDecisions(context, workItemId, store, rbac));
        group.MapGet("/work-items/{workItemId}/decision",
            (string workItemId, HttpContext context) =>
                ListDecisions(context, workItemId, store, rbac));

        group.MapPost("/work-items/{workItemId}/decision",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDecisionReview,
                    out var scope, out var error))
            {
                return error!;
            }

            var actor = OperationsEndpointSupport.Actor(context);
            if (!string.Equals(actor.Type, "human", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(actor.Id))
            {
                return OperationsProblems.Forbidden(context);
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

                var hasOutcome = body.TryGetProperty("outcome", out var outcomeElement)
                    && outcomeElement.ValueKind != JsonValueKind.Null;
                var outcome = OperationsEndpointSupport.OptionalString(body, "outcome");
                var prompt = OperationsEndpointSupport.OptionalString(body, "prompt");
                var note = OperationsEndpointSupport.OptionalString(body, "note");
                var decisionId = OperationsEndpointSupport.OptionalString(body, "decisionId");
                var dueAt = OptionalDateTime(body, "dueAt");
                var expectedVersion = OperationsEndpointSupport.OptionalInt(
                    body,
                    "expectedVersion") ?? headerVersion;
                if (hasOutcome && audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                WorkItemDecisionResult? result;
                if (!hasOutcome)
                {
                    result = store.CreateWorkItemDecision(
                        scope.OrganizationId,
                        workItemId,
                        prompt,
                        dueAt,
                        null,
                        null,
                        null,
                        expectedVersion,
                        actor,
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    var createdResponse = new WorkItemDecisionResponseDto(
                        OperationsWorkDtoMapper.Decision(result.Decision),
                        ToWorkItemDto(store, scope, result.CurrentWorkItem));
                    context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                        createdResponse.WorkItem.WorkItemId,
                        createdResponse.WorkItem.Version);
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status201Created,
                        OperationsEndpointSupport.Serialize(createdResponse),
                        resourceId: createdResponse.Decision.DecisionId);
                    return OperationsEndpointSupport.Json(
                        createdResponse,
                        StatusCodes.Status201Created);
                }

                var openDecisions = store.ListWorkItemDecisions(
                    scope.OrganizationId,
                    workItemId,
                    DecisionStatuses.Open);
                if (openDecisions.Count > 0 || decisionId is not null)
                {
                    result = store.RecordWorkItemDecision(
                        scope.OrganizationId,
                        workItemId,
                        decisionId ?? openDecisions[0].DecisionId,
                        outcome,
                        note,
                        null,
                        expectedVersion,
                        actor,
                        DateTimeOffset.UtcNow);
                }
                else
                {
                    result = store.CreateWorkItemDecision(
                        scope.OrganizationId,
                        workItemId,
                        prompt,
                        dueAt,
                        outcome,
                        note,
                        null,
                        expectedVersion,
                        actor,
                        DateTimeOffset.UtcNow);
                }

                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["decisionId"] = result.Decision.DecisionId,
                    ["workItemId"] = workItemId,
                    ["outcome"] = result.Decision.Outcome!,
                    ["deciderUserId"] = actor.Id!,
                };
                if (result.Decision.OperationId is not null)
                {
                    metadata["operationId"] = result.Decision.OperationId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.DecisionRecorded,
                        scope.OrganizationId,
                        "record",
                        "decision",
                        result.Decision.DecisionId,
                        metadata),
                    rollback: result.PreviousDecision is not null
                        ? () => store.RestoreRecordedDecision(
                            result.PreviousDecision,
                            result.PreviousWorkItem,
                            result.TimelineId,
                            result.EventId)
                        : () => store.RollbackCreatedRecordedDecision(
                            scope.OrganizationId,
                            result.Decision.DecisionId,
                            result.PreviousWorkItem,
                            result.TimelineId,
                            result.EventId));
                var response = new WorkItemDecisionResponseDto(
                    OperationsWorkDtoMapper.Decision(result.Decision),
                    ToWorkItemDto(store, scope, result.CurrentWorkItem));
                var status = result.PreviousDecision is null
                    ? StatusCodes.Status201Created
                    : StatusCodes.Status200OK;
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    response.WorkItem.WorkItemId,
                    response.WorkItem.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    status,
                    OperationsEndpointSupport.Serialize(response),
                    resourceId: response.Decision.DecisionId);
                return OperationsEndpointSupport.Json(response, status);
            });
        });
    }

    private static IResult ListDecisions(
        HttpContext context,
        string workItemId,
        OperationsStore store,
        RbacService rbac)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsRead,
                out var scope, out var error))
        {
            return error!;
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
            {
                return OperationsProblems.NotFound(context, "work_item", workItemId);
            }

            var status = context.Request.Query["status"].ToString();
            var items = store.ListWorkItemDecisions(
                    scope.OrganizationId,
                    workItemId,
                    string.IsNullOrWhiteSpace(status) ? null : status)
                .Select(OperationsWorkDtoMapper.Decision)
                .ToArray();
            return OperationsEndpointSupport.Json(new { items });
        });
    }

    private static WorkItemDto ToWorkItemDto(
        OperationsStore store,
        OperationsScope scope,
        WorkItemRecord record) =>
        OperationsWorkDtoMapper.WorkItem(
            record,
            store.ListWorkItemDependencies(scope.OrganizationId, record.WorkItemId),
            store.GetWorkItemCompletionReadiness(scope.OrganizationId, record.WorkItemId));

    private static IResult? ValidateAssignee(
        HttpContext context,
        RbacService rbac,
        OperationsStore store,
        OperationsScope scope,
        string? assigneeType,
        string? assigneeId)
    {
        var type = assigneeType?.Trim().ToLowerInvariant() ?? string.Empty;
        var id = assigneeId?.Trim() ?? string.Empty;
        if (!WorkItemAssigneeTypes.IsValid(type))
        {
            throw new OperationsValidationException(
                "assigneeType must be person, team or queue.");
        }

        if (id.Length == 0)
        {
            throw new OperationsValidationException("assigneeId is required.");
        }

        switch (type)
        {
            case WorkItemAssigneeTypes.Person:
                RequireActiveMember(rbac, scope, id, "assigneeId");
                return null;
            case WorkItemAssigneeTypes.Team:
                if (store.GetTeam(scope.OrganizationId, id) is null)
                {
                    return OperationsProblems.NotFound(context, "team", id);
                }

                return null;
            default:
                if (store.GetQueue(scope.OrganizationId, id) is null)
                {
                    return OperationsProblems.NotFound(context, "queue", id);
                }

                return null;
        }
    }

    private static void ValidateMemberUsers(
        RbacService rbac,
        OperationsScope scope,
        IReadOnlyList<string>? userIds)
    {
        if (userIds is null)
        {
            return;
        }

        foreach (var userId in userIds)
        {
            RequireActiveMember(rbac, scope, userId, "memberUserIds");
        }
    }

    private static void RequireActiveMember(
        RbacService rbac,
        OperationsScope scope,
        string userId,
        string field)
    {
        var member = rbac.Store.GetOrganizationMembers(scope.OrganizationId)
            .FirstOrDefault(item =>
                string.Equals(item.UserId, userId, StringComparison.Ordinal));
        if (member is null
            || !string.Equals(member.Status, "active", StringComparison.Ordinal))
        {
            throw new OperationsValidationException(
                $"{field} must reference an active member of the organization.");
        }
    }

    private static IReadOnlyList<string>? OptionalStringList(
        JsonElement body,
        string name,
        out bool specified)
    {
        specified = false;
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        specified = true;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new OperationsValidationException(
                $"{name} must be an array of strings.");
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new OperationsValidationException(
                    $"{name} must be an array of strings.");
            }

            items.Add(item.GetString() ?? string.Empty);
        }

        return items;
    }

    private static string? PatchNullableIdentifier(
        JsonElement body,
        string name,
        out bool specified)
    {
        specified = false;
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        specified = true;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException(
                $"{name} must be a string or null.");
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static bool TryPatchDateTime(
        JsonElement body,
        string name,
        out DateTimeOffset? value)
    {
        value = null;
        if (!body.TryGetProperty(name, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string or null.");
        }

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new OperationsValidationException(
                $"{name} must be an ISO 8601 timestamp.");
        }

        value = parsed.ToUniversalTime();
        return true;
    }

    private static IResult? CheckWorkItemIfMatch(
        HttpContext context,
        OperationsStore store,
        OperationsScope scope,
        WorkItemRecord current,
        out int? expectedVersion)
    {
        expectedVersion = null;
        var header = context.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var currentTag = OperationsEndpointSupport.WorkItemEtag(
            current.WorkItemId,
            current.Version);
        var candidates = header.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value);
        if (!candidates.Any(value => value == "*" || string.Equals(value, currentTag, StringComparison.Ordinal)))
        {
            return OperationsProblems.PreconditionFailedWithCurrent(
                context,
                ToWorkItemDto(store, scope, current));
        }

        expectedVersion = current.Version;
        return null;
    }

    private static IResult ExecuteWorkItem(
        HttpContext context,
        OperationsStore store,
        OperationsScope scope,
        string workItemId,
        Func<IResult> action) =>
        OperationsEndpointSupport.Execute(
            context,
            action,
            exception =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return null;
                }

                var dto = ToWorkItemDto(store, scope, current);
                return exception is OperationsPreconditionFailedException
                    ? OperationsProblems.PreconditionFailedWithCurrent(context, dto)
                    : OperationsProblems.ConflictWithCurrent(context, exception.Message, dto);
            });

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static long? ParseQueryCursor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!long.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed)
            || parsed < 0)
        {
            throw new OperationsValidationException(
                "cursor must be a non-negative integer sequence.");
        }

        return parsed;
    }

    private static int ParseQueryInt(string? value, int defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return parsed;
    }

    private static DateTimeOffset? ParseQueryDate(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new OperationsValidationException($"{name} must be an ISO 8601 timestamp.");
        }

        return parsed.ToUniversalTime();
    }
}
