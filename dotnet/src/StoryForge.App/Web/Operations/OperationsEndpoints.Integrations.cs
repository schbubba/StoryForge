using System.Text.Json;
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
    private static void MapIntegrations(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        OperationsIntegrationService integrationService)
    {
        MapIntegrationAdmin(group, store, rbac, audit);
        MapIntegrationActionAdmin(group, store, rbac, audit);
        MapIntegrationInbound(group, store, integrationService);
    }

    private static void MapIntegrationAdmin(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/integrations", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
                OperationsEndpointSupport.Json(new
                {
                    connections = store.ListConnections(scope.OrganizationId),
                    grants = store.ListGrants(scope.OrganizationId),
                    endpoints = store.ListEndpoints(scope.OrganizationId),
                    actions = store.ListActions(scope.OrganizationId, limit: 100),
                    exceptions = store.ListExceptions(scope.OrganizationId, limit: 100),
                    receipts = store.ListReceipts(scope.OrganizationId, limit: 50),
                    asOf = DateTimeOffset.UtcNow,
                }));
        });

        group.MapPost("/integrations/connections", async (HttpContext context) =>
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

            var config = OperationsRequestValues.OptionalElement(body, "config");
            if (await ValidateWebhookConfigAsync(context, config) is { } invalid)
            {
                return invalid;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var input = new IntegrationConnectionWriteInput(
                    OperationsRequestValues.StringValue(body, "name"),
                    OperationsRequestValues.StringValue(body, "adapterKind"),
                    OperationsRequestValues.StringValue(body, "secretReference"),
                    OperationsRequestValues.StringValue(body, "status"),
                    config);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.CreateConnection(scope.OrganizationId, input, DateTimeOffset.UtcNow);
                var created = result.Current;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.IntegrationConnectionChanged,
                        scope.OrganizationId,
                        "create",
                        "integration_connection",
                        created.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = created.ConnectionId,
                            ["changeType"] = "created",
                            ["adapterKind"] = created.AdapterKind,
                            ["changedFields"] = result.ChangedFields,
                            ["version"] = created.Version,
                        }),
                    rollback: () => store.DeleteConnectionForRollback(
                        scope.OrganizationId, created.ConnectionId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.ConnectionId, created.UpdatedAt);
                var location = $"{RoutePrefix}/integrations/connections/{created.ConnectionId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created, serialized, location, created.ConnectionId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/integrations/connections/{connectionId}",
            (string connectionId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsIntegrationsManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var connection = store.GetConnection(scope.OrganizationId, connectionId);
                if (connection is null)
                {
                    return OperationsProblems.NotFound(
                        context, "integration_connection", connectionId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    connection.ConnectionId, connection.UpdatedAt);
                return OperationsEndpointSupport.Json(new
                {
                    connection,
                    grants = store.ListGrants(scope.OrganizationId, connectionId),
                });
            });
        });

        group.MapPatch("/integrations/connections/{connectionId}",
            async (string connectionId, HttpContext context) =>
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

            var config = OperationsRequestValues.OptionalElement(body, "config");
            IntegrationConnectionRecord? current;
            DateTimeOffset? expected = null;
            try
            {
                current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(
                        context, "integration_connection", connectionId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.ConnectionId, current.UpdatedAt,
                        out expected) is { } precondition)
                {
                    return precondition;
                }
            }
            catch (OperationsValidationException exception)
            {
                return OperationsProblems.Validation(context, exception.Message);
            }

            if (await ValidateWebhookConfigAsync(context, config) is { } invalid)
            {
                return invalid;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var input = new IntegrationConnectionWriteInput(
                    OperationsRequestValues.OptionalString(body, "name"),
                    OperationsRequestValues.OptionalString(body, "adapterKind"),
                    OperationsRequestValues.OptionalString(body, "secretReference"),
                    OperationsRequestValues.OptionalString(body, "status"),
                    config);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateConnection(
                    scope.OrganizationId, connectionId, input,
                    expected ?? current!.UpdatedAt, DateTimeOffset.UtcNow);
                var updated = result.Current;
                if (result.ChangedFields.Count > 0)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.IntegrationConnectionChanged,
                            scope.OrganizationId,
                            "update",
                            "integration_connection",
                            updated.ConnectionId,
                            new Dictionary<string, object?>
                            {
                                ["connectionId"] = updated.ConnectionId,
                                ["changeType"] = "updated",
                                ["adapterKind"] = updated.AdapterKind,
                                ["changedFields"] = result.ChangedFields,
                                ["version"] = updated.Version,
                            }));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    updated.ConnectionId, updated.UpdatedAt);
                var serialized = OperationsEndpointSupport.Serialize(updated);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, serialized, resourceId: updated.ConnectionId);
                return OperationsEndpointSupport.Json(updated);
            });
        });

        group.MapPost("/integrations/connections/{connectionId}/grants",
            async (string connectionId, HttpContext context) =>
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
                var input = new IntegrationGrantWriteInput(
                    OperationsRequestValues.StringValue(body, "granteeType"),
                    OperationsRequestValues.StringValue(body, "granteeId"),
                    OperationsRequestValues.StringListValue(body, "operations"),
                    OperationsRequestValues.StringValue(body, "status"));
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.CreateGrant(
                    scope.OrganizationId, connectionId, input, DateTimeOffset.UtcNow);
                var created = result.Current;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.IntegrationGrantChanged,
                        scope.OrganizationId,
                        "create",
                        "integration_grant",
                        created.GrantId,
                        new Dictionary<string, object?>
                        {
                            ["grantId"] = created.GrantId,
                            ["connectionId"] = created.ConnectionId,
                            ["changeType"] = "created",
                            ["granteeType"] = created.GranteeType,
                            ["granteeId"] = created.GranteeId,
                            ["changedFields"] = result.ChangedFields,
                            ["version"] = created.Version,
                        }),
                    rollback: () => store.DeleteGrantForRollback(
                        scope.OrganizationId, created.GrantId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.GrantId, created.UpdatedAt);
                var location = $"{RoutePrefix}/integrations/grants/{created.GrantId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created, serialized, location, created.GrantId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapPatch("/integrations/grants/{grantId}",
            async (string grantId, HttpContext context) =>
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
                var current = store.GetGrant(scope.OrganizationId, grantId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "integration_grant", grantId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.GrantId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var input = new IntegrationGrantWriteInput(
                    null, null,
                    OperationsRequestValues.StringListValue(body, "operations"),
                    OperationsRequestValues.OptionalString(body, "status"));
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateGrant(
                    scope.OrganizationId, grantId, input,
                    expected ?? current.UpdatedAt, DateTimeOffset.UtcNow);
                var updated = result.Current;
                if (result.ChangedFields.Count > 0)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.IntegrationGrantChanged,
                            scope.OrganizationId,
                            "update",
                            "integration_grant",
                            updated.GrantId,
                            new Dictionary<string, object?>
                            {
                                ["grantId"] = updated.GrantId,
                                ["connectionId"] = updated.ConnectionId,
                                ["changeType"] = "updated",
                                ["granteeType"] = updated.GranteeType,
                                ["granteeId"] = updated.GranteeId,
                                ["changedFields"] = result.ChangedFields,
                                ["version"] = updated.Version,
                            }));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    updated.GrantId, updated.UpdatedAt);
                var serialized = OperationsEndpointSupport.Serialize(updated);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, serialized, resourceId: updated.GrantId);
                return OperationsEndpointSupport.Json(updated);
            });
        });

        group.MapPost("/integrations/endpoints", async (HttpContext context) =>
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
                var input = new IntegrationEndpointWriteInput(
                    OperationsRequestValues.StringValue(body, "connectionId"),
                    OperationsRequestValues.StringValue(body, "name"),
                    OperationsRequestValues.StringValue(body, "mappingType"),
                    OperationsRequestValues.OptionalElement(body, "mappingConfig"),
                    OperationsRequestValues.StringValue(body, "status"),
                    OperationsRequestValues.OptionalInt(body, "maxBodyBytes"),
                    OperationsRequestValues.OptionalInt(body, "rateLimitPerMinute"),
                    OperationsRequestValues.OptionalInt(body, "replayWindowSeconds"));
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.CreateEndpoint(scope.OrganizationId, input, DateTimeOffset.UtcNow);
                var created = result.Current;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.IntegrationEndpointChanged,
                        scope.OrganizationId,
                        "create",
                        "integration_endpoint",
                        created.EndpointId,
                        new Dictionary<string, object?>
                        {
                            ["endpointId"] = created.EndpointId,
                            ["connectionId"] = created.ConnectionId,
                            ["changeType"] = "created",
                            ["mappingType"] = created.MappingType,
                            ["changedFields"] = result.ChangedFields,
                            ["version"] = created.Version,
                        }),
                    rollback: () => store.DeleteEndpointForRollback(
                        scope.OrganizationId, created.EndpointId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.EndpointId, created.UpdatedAt);
                var location = $"{RoutePrefix}/integrations/endpoints/{created.EndpointId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created, serialized, location, created.EndpointId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapPatch("/integrations/endpoints/{endpointId}",
            async (string endpointId, HttpContext context) =>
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
                var current = store.GetEndpoint(scope.OrganizationId, endpointId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(
                        context, "integration_endpoint", endpointId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, current.EndpointId, current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var input = new IntegrationEndpointWriteInput(
                    OperationsRequestValues.OptionalString(body, "connectionId"),
                    OperationsRequestValues.OptionalString(body, "name"),
                    OperationsRequestValues.OptionalString(body, "mappingType"),
                    OperationsRequestValues.OptionalElement(body, "mappingConfig"),
                    OperationsRequestValues.OptionalString(body, "status"),
                    OperationsRequestValues.OptionalInt(body, "maxBodyBytes"),
                    OperationsRequestValues.OptionalInt(body, "rateLimitPerMinute"),
                    OperationsRequestValues.OptionalInt(body, "replayWindowSeconds"));
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateEndpoint(
                    scope.OrganizationId, endpointId, input,
                    expected ?? current.UpdatedAt, DateTimeOffset.UtcNow);
                var updated = result.Current;
                if (result.ChangedFields.Count > 0)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.IntegrationEndpointChanged,
                            scope.OrganizationId,
                            "update",
                            "integration_endpoint",
                            updated.EndpointId,
                            new Dictionary<string, object?>
                            {
                                ["endpointId"] = updated.EndpointId,
                                ["connectionId"] = updated.ConnectionId,
                                ["changeType"] = "updated",
                                ["mappingType"] = updated.MappingType,
                                ["changedFields"] = result.ChangedFields,
                                ["version"] = updated.Version,
                            }));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    updated.EndpointId, updated.UpdatedAt);
                var serialized = OperationsEndpointSupport.Serialize(updated);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, serialized, resourceId: updated.EndpointId);
                return OperationsEndpointSupport.Json(updated);
            });
        });
    }

    private static async Task<IResult?> ValidateWebhookConfigAsync(
        HttpContext context,
        JsonElement? config)
    {
        try
        {
            await WebhookDestinationPolicy.ValidateForSaveAsync(
                config, context.RequestAborted);
            return null;
        }
        catch (OperationsValidationException exception)
        {
            return OperationsProblems.Validation(context, exception.Message);
        }
    }

}
