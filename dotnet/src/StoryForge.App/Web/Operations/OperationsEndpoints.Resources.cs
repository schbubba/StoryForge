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
                var from = OperationsRequestValues.RequiredQueryTimestamp(context.Request.Query["from"].ToString(), "from");
                var to = OperationsRequestValues.RequiredQueryTimestamp(context.Request.Query["to"].ToString(), "to");
                var asOf = OperationsRequestValues.OptionalQueryTimestamp(context.Request.Query["asOf"].ToString(), "asOf")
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
                var from = OperationsRequestValues.RequiredQueryTimestamp(context.Request.Query["from"].ToString(), "from");
                var to = OperationsRequestValues.RequiredQueryTimestamp(context.Request.Query["to"].ToString(), "to");
                var asOf = OperationsRequestValues.OptionalQueryTimestamp(context.Request.Query["asOf"].ToString(), "asOf")
                    ?? DateTimeOffset.UtcNow;
                var quantity = OperationsRequestValues.OptionalQueryInt(context.Request.Query["quantity"].ToString(), "quantity") ?? 1;
                var limit = OperationsRequestValues.OptionalQueryInt(context.Request.Query["limit"].ToString(), "limit") ?? 5;
                if (limit < 1 || limit > 20)
                {
                    throw new OperationsValidationException("limit must be between 1 and 20.");
                }

                var alternatives = store.GetResourceAlternatives(
                    scope.OrganizationId, resourceId, from, to, quantity, asOf, limit);
                return OperationsEndpointSupport.Json(alternatives);
            });
        });

        MapReservationRoutes(group, store, rbac, audit);
    }

    private static IReadOnlyList<string> NonEmpty(IReadOnlyList<string> values) =>
        values.Count > 0 ? values : ["changed"];
}
