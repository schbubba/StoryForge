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

            var config = ElementValue(body, "config");
            if (await ValidateWebhookConfigAsync(context, config) is { } invalid)
            {
                return invalid;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var input = new IntegrationConnectionWriteInput(
                    StringValue(body, "name"),
                    StringValue(body, "adapterKind"),
                    StringValue(body, "secretReference"),
                    StringValue(body, "status"),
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

            var config = ElementValue(body, "config");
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
                    OptionalStringValue(body, "name"),
                    OptionalStringValue(body, "adapterKind"),
                    OptionalStringValue(body, "secretReference"),
                    OptionalStringValue(body, "status"),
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
                    StringValue(body, "granteeType"),
                    StringValue(body, "granteeId"),
                    StringListValue(body, "operations"),
                    StringValue(body, "status"));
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
                    StringListValue(body, "operations"),
                    OptionalStringValue(body, "status"));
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
                    StringValue(body, "connectionId"),
                    StringValue(body, "name"),
                    StringValue(body, "mappingType"),
                    ElementValue(body, "mappingConfig"),
                    StringValue(body, "status"),
                    IntValue(body, "maxBodyBytes"),
                    IntValue(body, "rateLimitPerMinute"),
                    IntValue(body, "replayWindowSeconds"));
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
                    OptionalStringValue(body, "connectionId"),
                    OptionalStringValue(body, "name"),
                    OptionalStringValue(body, "mappingType"),
                    ElementValue(body, "mappingConfig"),
                    OptionalStringValue(body, "status"),
                    IntValue(body, "maxBodyBytes"),
                    IntValue(body, "rateLimitPerMinute"),
                    IntValue(body, "replayWindowSeconds"));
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
                    StringValue(body, "connectionId"),
                    StringValue(body, "operation"),
                    OptionalStringValue(body, "ruleId"),
                    StringValue(body, "idempotencyKey") ?? key,
                    ElementValue(body, "payload"));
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
                    OptionalStringValue(body, "resolutionNote"), DateTimeOffset.UtcNow);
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

    private static void MapIntegrationInbound(
        RouteGroupBuilder group,
        OperationsStore store,
        OperationsIntegrationService integrationService)
    {
        group.MapPost("/integrations/inbound/{endpointId}",
            async (string endpointId, HttpContext context) =>
        {
            var endpoint = store.FindInboundEndpoint(endpointId);
            if (endpoint is null)
            {
                return OperationsProblems.NotFound(context, "integration_endpoint", endpointId);
            }

            var (body, tooLarge) = await ReadLimitedBodyAsync(context, endpoint.MaxBodyBytes);
            var headers = context.Request.Headers
                .ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.ToString(),
                    StringComparer.OrdinalIgnoreCase);
            try
            {
                var result = await integrationService.ProcessInboundAsync(
                    endpoint, headers, body, tooLarge, context.RequestAborted);
                if (result.Accepted)
                {
                    return OperationsEndpointSupport.Json(new
                    {
                        accepted = true,
                        duplicate = result.Duplicate,
                        receiptId = result.ReceiptId,
                    }, result.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status202Accepted);
                }

                var status = result.ReasonCode switch
                {
                    "payload.too_large" => StatusCodes.Status413PayloadTooLarge,
                    "rate.limited" => StatusCodes.Status429TooManyRequests,
                    "signature.invalid" or "secret.unavailable" =>
                        StatusCodes.Status401Unauthorized,
                    "grant.required" or "endpoint.disabled" or "connection.disabled" =>
                        StatusCodes.Status403Forbidden,
                    "adapter.unavailable" or "adapter.error" =>
                        StatusCodes.Status503ServiceUnavailable,
                    _ => StatusCodes.Status400BadRequest,
                };
                return OperationsProblems.Create(
                    context,
                    status,
                    "integration.event.rejected",
                    "Inbound event rejected",
                    "The inbound event was rejected.");
            }
            catch (AuditUnavailableException)
            {
                return OperationsProblems.Create(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "operations.audit-unavailable",
                    "Audit unavailable",
                    "The mandatory integration audit event cannot be recorded.");
            }
        });
    }

    private static async Task<(byte[] Body, bool TooLarge)> ReadLimitedBodyAsync(
        HttpContext context,
        int maxBytes)
    {
        if (context.Request.ContentLength is > 0 and var length && length > maxBytes)
        {
            return ([], true);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await context.Request.Body.ReadAsync(
                chunk, context.RequestAborted);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                return ([], true);
            }

            buffer.Write(chunk, 0, read);
        }

        return (buffer.ToArray(), false);
    }

    private static string? StringValue(JsonElement body, string name)
    {
        return body.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string? OptionalStringValue(JsonElement body, string name)
    {
        return body.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Null => null,
                _ => throw new OperationsValidationException($"{name} must be a string."),
            }
            : null;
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

    private static JsonElement? ElementValue(JsonElement body, string name)
    {
        return body.TryGetProperty(name, out var value)
            && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
            ? value
            : null;
    }

    private static int? IntValue(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return number;
    }

    private static IReadOnlyList<string>? StringListValue(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new OperationsValidationException($"{name} must be an array of strings.");
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new OperationsValidationException($"{name} must be an array of strings.");
            }

            items.Add(item.GetString()!);
        }

        return items;
    }
}
