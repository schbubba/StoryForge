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
    private sealed record ReservationCommandCall(
        string Action,
        DateTimeOffset? StartAt,
        DateTimeOffset? EndAt,
        int? HoldMinutes,
        string? ReasonCode);

    private static void MapResources(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/resource-types", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
                OperationsEndpointSupport.Json(new
                {
                    items = store.ListResourceTypes(scope.OrganizationId),
                }));
        });

        group.MapPost("/resource-types", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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
                var input = ReadResourceTypeInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.CreateResourceType(
                    scope.OrganizationId,
                    input,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                var created = result.Current!;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.ResourceChanged,
                        scope.OrganizationId,
                        "create",
                        "resource_type",
                        created.ResourceTypeId,
                        new Dictionary<string, object?>
                        {
                            ["resourceTypeId"] = created.ResourceTypeId,
                            ["changeType"] = "created",
                            ["capacityShape"] = created.CapacityShape,
                            ["changedFields"] = result.ChangedFields,
                            ["version"] = created.Version,
                        }),
                    rollback: () => store.RemoveResourceTypeForRollback(
                        scope.OrganizationId, created.ResourceTypeId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.ResourceTypeId, created.UpdatedAt);
                var location = $"{RoutePrefix}/resource-types/{created.ResourceTypeId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    serialized,
                    location,
                    created.ResourceTypeId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/resource-types/{resourceTypeId}", (string resourceTypeId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var resourceType = store.GetResourceType(scope.OrganizationId, resourceTypeId);
                if (resourceType is null)
                {
                    return OperationsProblems.NotFound(context, "resource_type", resourceTypeId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    resourceType.ResourceTypeId, resourceType.UpdatedAt);
                return OperationsEndpointSupport.Json(resourceType);
            });
        });

        group.MapPatch("/resource-types/{resourceTypeId}", async (string resourceTypeId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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
                var current = store.GetResourceType(scope.OrganizationId, resourceTypeId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "resource_type", resourceTypeId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.ResourceTypeId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var input = ReadResourceTypeInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateResourceType(
                    scope.OrganizationId,
                    resourceTypeId,
                    input,
                    expected ?? current.UpdatedAt,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "resource_type", resourceTypeId);
                }

                var updated = result.Current!;
                if (result.Changed)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.ResourceChanged,
                            scope.OrganizationId,
                            "update",
                            "resource_type",
                            updated.ResourceTypeId,
                            new Dictionary<string, object?>
                            {
                                ["resourceTypeId"] = updated.ResourceTypeId,
                                ["changeType"] = "updated",
                                ["capacityShape"] = updated.CapacityShape,
                                ["changedFields"] = result.ChangedFields,
                                ["version"] = updated.Version,
                            }),
                        rollback: () => store.RestoreResourceType(
                            scope.OrganizationId, result.Previous!));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    updated.ResourceTypeId, updated.UpdatedAt);
                var serialized = OperationsEndpointSupport.Serialize(updated);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    serialized,
                    resourceId: updated.ResourceTypeId);
                return OperationsEndpointSupport.Json(updated);
            });
        });

        group.MapDelete("/resource-types/{resourceTypeId}", async (string resourceTypeId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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
                var current = store.GetResourceType(scope.OrganizationId, resourceTypeId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "resource_type", resourceTypeId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.ResourceTypeId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.DeleteResourceType(
                    scope.OrganizationId,
                    resourceTypeId,
                    expected ?? current.UpdatedAt,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "resource_type", resourceTypeId);
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.ResourceChanged,
                        scope.OrganizationId,
                        "delete",
                        "resource_type",
                        resourceTypeId,
                        new Dictionary<string, object?>
                        {
                            ["resourceTypeId"] = resourceTypeId,
                            ["changeType"] = "deleted",
                            ["capacityShape"] = current.CapacityShape,
                            ["changedFields"] = NonEmpty(result.ChangedFields),
                            ["version"] = current.Version,
                        }),
                    rollback: () => store.RestoreResourceType(
                        scope.OrganizationId, result.Previous ?? current));
                var response = new { deleted = true, resourceTypeId };
                var serialized = OperationsEndpointSupport.Serialize(response);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    serialized,
                    resourceId: resourceTypeId);
                return OperationsEndpointSupport.Json(response);
            });
        });

        group.MapGet("/resources", (string? status, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
                OperationsEndpointSupport.Json(new
                {
                    items = store.ListResources(scope.OrganizationId, status),
                }));
        });

        group.MapPost("/resources", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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
                var input = ReadResourceInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.CreateResource(
                    scope.OrganizationId,
                    input,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                var created = result.Current!;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.ResourceChanged,
                        scope.OrganizationId,
                        "create",
                        "resource",
                        created.ResourceId,
                        new Dictionary<string, object?>
                        {
                            ["resourceId"] = created.ResourceId,
                            ["resourceTypeId"] = created.ResourceTypeId,
                            ["changeType"] = "created",
                            ["capacityShape"] = created.CapacityShape,
                            ["changedFields"] = result.ChangedFields,
                            ["version"] = created.Version,
                        }),
                    rollback: () => store.RemoveResourceForRollback(
                        scope.OrganizationId, created.ResourceId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.ResourceId, created.UpdatedAt);
                var location = $"{RoutePrefix}/resources/{created.ResourceId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    serialized,
                    location,
                    created.ResourceId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/resources/{resourceId}", (string resourceId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var resource = store.GetResource(scope.OrganizationId, resourceId);
                if (resource is null)
                {
                    return OperationsProblems.NotFound(context, "resource", resourceId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    resource.ResourceId, resource.UpdatedAt);
                return OperationsEndpointSupport.Json(resource);
            });
        });

        group.MapPatch("/resources/{resourceId}", async (string resourceId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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
                var current = store.GetResource(scope.OrganizationId, resourceId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "resource", resourceId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.ResourceId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var input = ReadResourceInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateResource(
                    scope.OrganizationId,
                    resourceId,
                    input,
                    expected ?? current.UpdatedAt,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "resource", resourceId);
                }

                var updated = result.Current!;
                if (result.Changed)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.ResourceChanged,
                            scope.OrganizationId,
                            "update",
                            "resource",
                            updated.ResourceId,
                            new Dictionary<string, object?>
                            {
                                ["resourceId"] = updated.ResourceId,
                                ["resourceTypeId"] = updated.ResourceTypeId,
                                ["changeType"] = "updated",
                                ["capacityShape"] = updated.CapacityShape,
                                ["changedFields"] = result.ChangedFields,
                                ["version"] = updated.Version,
                            }),
                        rollback: () => store.RestoreResource(
                            scope.OrganizationId, result.Previous!));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    updated.ResourceId, updated.UpdatedAt);
                var serialized = OperationsEndpointSupport.Serialize(updated);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    serialized,
                    resourceId: updated.ResourceId);
                return OperationsEndpointSupport.Json(updated);
            });
        });

        group.MapDelete("/resources/{resourceId}", async (string resourceId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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
                var current = store.GetResource(scope.OrganizationId, resourceId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "resource", resourceId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.ResourceId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.DeleteResource(
                    scope.OrganizationId,
                    resourceId,
                    expected ?? current.UpdatedAt,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "resource", resourceId);
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.ResourceChanged,
                        scope.OrganizationId,
                        "delete",
                        "resource",
                        resourceId,
                        new Dictionary<string, object?>
                        {
                            ["resourceId"] = resourceId,
                            ["resourceTypeId"] = current.ResourceTypeId,
                            ["changeType"] = "deleted",
                            ["capacityShape"] = current.CapacityShape,
                            ["changedFields"] = NonEmpty(result.ChangedFields),
                            ["version"] = current.Version,
                        }),
                    rollback: () => store.RestoreResource(
                        scope.OrganizationId, result.Previous ?? current));
                var response = new { deleted = true, resourceId };
                var serialized = OperationsEndpointSupport.Serialize(response);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    serialized,
                    resourceId: resourceId);
                return OperationsEndpointSupport.Json(response);
            });
        });

        group.MapGet("/resources/{resourceId}/availability", (string resourceId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var from = ParseQueryTimestamp(context.Request.Query["from"].ToString(), "from", required: true)!.Value;
                var to = ParseQueryTimestamp(context.Request.Query["to"].ToString(), "to", required: true)!.Value;
                var asOf = ParseQueryTimestamp(context.Request.Query["asOf"].ToString(), "asOf", required: false)
                    ?? DateTimeOffset.UtcNow;
                var availability = store.GetResourceAvailability(
                    scope.OrganizationId, resourceId, from, to, asOf);
                if (availability is null)
                {
                    return OperationsProblems.NotFound(context, "resource", resourceId);
                }

                return OperationsEndpointSupport.Json(availability);
            });
        });

        group.MapGet("/resources/{resourceId}/alternatives", (string resourceId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var from = ParseQueryTimestamp(context.Request.Query["from"].ToString(), "from", required: true)!.Value;
                var to = ParseQueryTimestamp(context.Request.Query["to"].ToString(), "to", required: true)!.Value;
                var asOf = ParseQueryTimestamp(context.Request.Query["asOf"].ToString(), "asOf", required: false)
                    ?? DateTimeOffset.UtcNow;
                var quantity = ParseQueryInt(context.Request.Query["quantity"].ToString(), "quantity") ?? 1;
                var limit = ParseQueryInt(context.Request.Query["limit"].ToString(), "limit") ?? 5;
                if (limit < 1 || limit > 20)
                {
                    throw new OperationsValidationException("limit must be between 1 and 20.");
                }

                var alternatives = store.GetResourceAlternatives(
                    scope.OrganizationId, resourceId, from, to, quantity, asOf, limit);
                return OperationsEndpointSupport.Json(alternatives);
            });
        });

        group.MapGet("/reservations", (HttpContext context) =>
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
                var resourceId = query["resourceId"].ToString();
                var from = ParseQueryTimestamp(query["from"].ToString(), "from", required: false);
                var to = ParseQueryTimestamp(query["to"].ToString(), "to", required: false);
                var asOf = ParseQueryTimestamp(query["asOf"].ToString(), "asOf", required: false);
                var status = query["status"].ToString();
                var limit = ParseQueryInt(query["limit"].ToString(), "limit") ?? 200;
                if (asOf is null)
                {
                    store.ExpireReservationHolds(scope.OrganizationId, DateTimeOffset.UtcNow);
                }

                var sets = store.ListReservationSets(
                    scope.OrganizationId,
                    string.IsNullOrWhiteSpace(resourceId) ? null : resourceId,
                    from,
                    to,
                    string.IsNullOrWhiteSpace(status) ? null : status,
                    asOf,
                    limit);
                return OperationsEndpointSupport.Json(new { items = sets });
            });
        });

        group.MapGet("/reservations/{reservationSetId}", (string reservationSetId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (string.IsNullOrWhiteSpace(context.Request.Query["asOf"].ToString()))
                {
                    store.ExpireReservationHolds(scope.OrganizationId, DateTimeOffset.UtcNow);
                }

                var set = store.GetReservationSet(scope.OrganizationId, reservationSetId);
                if (set is null)
                {
                    return OperationsProblems.NotFound(context, "reservation", reservationSetId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    set.ReservationSetId, set.Version);
                return OperationsEndpointSupport.Json(set);
            });
        });

        group.MapPost("/reservations", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsReservationsWrite,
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
                var input = ReadReservationCreateInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var created = store.HoldReservationSet(
                    scope.OrganizationId,
                    input,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                var metadata = ReservationAuditMetadata(created);
                metadata["resourceCount"] = created.Items.Count;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.ReservationCreated,
                        scope.OrganizationId,
                        "create",
                        "reservation",
                        created.ReservationSetId,
                        metadata),
                    rollback: () => store.RemoveReservationSetForRollback(
                        scope.OrganizationId, created.ReservationSetId));
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    created.ReservationSetId, created.Version);
                var location = $"{RoutePrefix}/reservations/{created.ReservationSetId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    serialized,
                    location,
                    created.ReservationSetId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapPost("/reservations/{reservationSetId}/confirm",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall("confirm", null, null, null, null)));

        group.MapPost("/reservations/{reservationSetId}/move",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: false,
                    body => new ReservationCommandCall(
                        "move",
                        RequiredTimestamp(body, "startAt"),
                        RequiredTimestamp(body, "endAt"),
                        OperationsEndpointSupport.OptionalInt(body, "holdMinutes"),
                        null)));

        group.MapPost("/reservations/{reservationSetId}/cancel",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall(
                        "cancel", null, null, null,
                        OperationsEndpointSupport.OptionalString(body, "reasonCode"))));

        group.MapPost("/reservations/{reservationSetId}/fulfill",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall("fulfill", null, null, null, null)));

        group.MapPost("/reservations/{reservationSetId}/mark-no-show",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall("no_show", null, null, null, null)));
    }

    private static async Task<IResult> ExecuteReservationCommandAsync(
        HttpContext context,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        string reservationSetId,
        bool allowEmpty,
        Func<JsonElement, ReservationCommandCall> read)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsReservationsWrite,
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
                context, bodyBytes, allowEmpty, out var body, out var parseError))
        {
            return parseError!;
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            var current = store.GetReservationSet(scope.OrganizationId, reservationSetId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "reservation", reservationSetId);
            }

            if (OperationsEndpointSupport.CheckIfMatchValue(
                    context,
                    OperationsEndpointSupport.WorkItemEtag(
                        current.ReservationSetId, current.Version)) is { } precondition)
            {
                return precondition;
            }

            var call = read(body);
            if (audit.Preflight() is { } unavailable)
            {
                return unavailable;
            }

            var actor = OperationsEndpointSupport.Actor(context);
            var now = DateTimeOffset.UtcNow;
            ReservationSetChangeResult? result = call.Action switch
            {
                "confirm" => store.ConfirmReservationSet(
                    scope.OrganizationId, reservationSetId, current.Version, actor, now),
                "move" => store.MoveReservationSet(
                    scope.OrganizationId, reservationSetId,
                    call.StartAt, call.EndAt, call.HoldMinutes,
                    current.Version, actor, now),
                "cancel" => store.CancelReservationSet(
                    scope.OrganizationId, reservationSetId,
                    call.ReasonCode, current.Version, actor, now),
                "fulfill" => store.FulfillReservationSet(
                    scope.OrganizationId, reservationSetId, current.Version, actor, now),
                "no_show" => store.MarkReservationSetNoShow(
                    scope.OrganizationId, reservationSetId, current.Version, actor, now),
                _ => throw new OperationsValidationException("Unknown reservation command."),
            };
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "reservation", reservationSetId);
            }

            var updated = result.Current!;
            if (result.Changed)
            {
                var metadata = ReservationAuditMetadata(updated);
                metadata["version"] = updated.Version;
                var eventType = call.Action == "cancel"
                    ? OperationsAuditEvents.ReservationCancelled
                    : OperationsAuditEvents.ReservationChanged;
                var actionName = call.Action == "no_show" ? "mark_no_show" : call.Action;
                if (call.Action == "cancel")
                {
                    metadata["priorStatus"] = result.Previous!.Status;
                    metadata["status"] = updated.Status;
                    if (!string.IsNullOrWhiteSpace(call.ReasonCode))
                    {
                        metadata["reasonCode"] = call.ReasonCode.Trim();
                    }
                }
                else
                {
                    metadata.Remove("status");
                    metadata["priorStatus"] = result.Previous!.Status;
                    metadata["newStatus"] = updated.Status;
                    metadata["changeType"] = call.Action switch
                    {
                        "confirm" => "confirmed",
                        "move" => "moved",
                        "fulfill" => "fulfilled",
                        "no_show" => "no_show",
                        _ => "changed",
                    };
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        eventType,
                        scope.OrganizationId,
                        actionName,
                        "reservation",
                        updated.ReservationSetId,
                        metadata),
                    rollback: () => store.RestoreReservationSet(
                        scope.OrganizationId, result.Previous!));
            }

            context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                updated.ReservationSetId, updated.Version);
            var serialized = OperationsEndpointSupport.Serialize(updated);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                serialized,
                resourceId: updated.ReservationSetId);
            return OperationsEndpointSupport.Json(updated);
        });
    }

    private static Dictionary<string, object?> ReservationAuditMetadata(ReservationSetRecord set)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["reservationSetId"] = set.ReservationSetId,
            ["status"] = set.Status,
        };
        if (set.OperationId is not null)
        {
            metadata["operationId"] = set.OperationId;
        }

        if (set.CommitmentId is not null)
        {
            metadata["commitmentId"] = set.CommitmentId;
        }

        if (set.WorkItemId is not null)
        {
            metadata["workItemId"] = set.WorkItemId;
        }

        return metadata;
    }

    private static ResourceTypeWriteInput ReadResourceTypeInput(JsonElement body)
    {
        try
        {
            var input = OperationsEndpointSupport.Deserialize<ResourceTypeWriteInput>(body)
                ?? throw new OperationsValidationException(
                    "The resource type request body is required.");
            return input with
            {
                DescriptionSpecified = body.TryGetProperty("description", out _),
            };
        }
        catch (JsonException)
        {
            throw new OperationsValidationException(
                "The resource type request body has an invalid shape.");
        }
    }

    private static ResourceWriteInput ReadResourceInput(JsonElement body)
    {
        try
        {
            var input = OperationsEndpointSupport.Deserialize<ResourceWriteInput>(body)
                ?? throw new OperationsValidationException(
                    "The resource request body is required.");
            return input with
            {
                DescriptionSpecified = body.TryGetProperty("description", out _),
                CalendarIdSpecified = body.TryGetProperty("calendarId", out _),
                ReferenceSpecified = body.TryGetProperty("referenceType", out _)
                    || body.TryGetProperty("referenceId", out _),
                LocationSpecified = body.TryGetProperty("location", out _),
            };
        }
        catch (JsonException)
        {
            throw new OperationsValidationException(
                "The resource request body has an invalid shape.");
        }
    }

    private static ReservationSetCreateInput ReadReservationCreateInput(JsonElement body)
    {
        var operationId = OperationsEndpointSupport.OptionalString(body, "operationId");
        var commitmentId = OperationsEndpointSupport.OptionalString(body, "commitmentId");
        var workItemId = OperationsEndpointSupport.OptionalString(body, "workItemId");
        var holdMinutes = OperationsEndpointSupport.OptionalInt(body, "holdMinutes");
        DateTimeOffset? topStart = OptionalTimestamp(body, "startAt");
        DateTimeOffset? topEnd = OptionalTimestamp(body, "endAt");
        var topQuantity = OperationsEndpointSupport.OptionalInt(body, "quantity");
        var items = new List<ReservationItemInput>();
        if (body.TryGetProperty("items", out var itemsElement))
        {
            if (itemsElement.ValueKind != JsonValueKind.Array)
            {
                throw new OperationsValidationException("items must be a JSON array.");
            }

            foreach (var item in itemsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new OperationsValidationException(
                        "Each reservation item must be a JSON object.");
                }

                items.Add(new ReservationItemInput(
                    OperationsEndpointSupport.OptionalString(item, "resourceId"),
                    OptionalTimestamp(item, "startAt") ?? topStart,
                    OptionalTimestamp(item, "endAt") ?? topEnd,
                    OperationsEndpointSupport.OptionalInt(item, "quantity") ?? topQuantity));
            }
        }
        else
        {
            items.Add(new ReservationItemInput(
                OperationsEndpointSupport.OptionalString(body, "resourceId"),
                topStart,
                topEnd,
                topQuantity));
        }

        return new ReservationSetCreateInput(
            items,
            operationId,
            commitmentId,
            workItemId,
            holdMinutes);
    }

    private static DateTimeOffset? OptionalTimestamp(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(
                value.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new OperationsValidationException(
                $"{name} must be an ISO 8601 timestamp.");
        }

        return parsed.ToUniversalTime();
    }

    private static DateTimeOffset RequiredTimestamp(JsonElement body, string name) =>
        OptionalTimestamp(body, name)
        ?? throw new OperationsValidationException($"{name} is required.");

    private static DateTimeOffset? ParseQueryTimestamp(string? value, string name, bool required)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required)
            {
                throw new OperationsValidationException($"{name} is required.");
            }

            return null;
        }

        if (!DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new OperationsValidationException(
                $"{name} must be an ISO 8601 timestamp.");
        }

        return parsed.ToUniversalTime();
    }

    private static int? ParseQueryInt(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return parsed;
    }

    private static IReadOnlyList<string> NonEmpty(IReadOnlyList<string> values) =>
        values.Count > 0 ? values : ["changed"];
}
