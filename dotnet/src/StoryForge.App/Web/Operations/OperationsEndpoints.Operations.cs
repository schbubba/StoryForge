using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapOperations(
        WebApplication app,
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        OperationsReferenceResolver resolver)
    {
        app.MapGet(RoutePrefix, (string? state, string? operationTypeKey, int? limit, int? offset, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var operations = store.ListOperations(
                    scope.OrganizationId,
                    state,
                    operationTypeKey,
                    limit ?? 50,
                    offset ?? 0);
                return OperationsEndpointSupport.Json(new
                {
                    items = operations.Select(OperationsDtoMapper.Operation).ToArray(),
                });
            });
        });

        app.MapPost(RoutePrefix, async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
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

            if (audit.Preflight() is { } unavailable)
            {
                return OperationsProblems.ServiceUnavailable(context);
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var operationTypeKey = OperationsEndpointSupport.OptionalString(body, "operationTypeKey");
                var typeVersion = OperationsEndpointSupport.OptionalInt(body, "typeVersion");
                var title = OperationsEndpointSupport.OptionalString(body, "title");
                var description = OperationsEndpointSupport.OptionalString(body, "description");
                var priority = OperationsEndpointSupport.OptionalString(body, "priority");
                var coordinator = OperationsEndpointSupport.OptionalString(body, "coordinatorUserId");
                var partyId = OperationsEndpointSupport.OptionalString(body, "partyId");
                var fields = OperationsEndpointSupport.OptionalObject(body, "fields");
                OperationsEndpointSupport.ValidateCoordinator(rbac, scope, coordinator);
                var actor = OperationsEndpointSupport.Actor(context);
                var created = store.CreateOperation(
                    scope.OrganizationId,
                    operationTypeKey ?? string.Empty,
                    typeVersion,
                    title,
                    description,
                    priority,
                    coordinator,
                    partyId,
                    fields,
                    actor,
                    DateTimeOffset.UtcNow);
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.OperationCreated,
                        scope.OrganizationId,
                        "create",
                        "operation",
                        created.OperationId,
                        new Dictionary<string, object?>
                        {
                            ["operationId"] = created.OperationId,
                            ["operationTypeKey"] = created.OperationTypeKey,
                            ["typeVersion"] = created.OperationTypeVersion,
                            ["state"] = created.State,
                        }),
                    rollback: () => store.DeleteCreatedOperation(
                        scope.OrganizationId,
                        created.OperationId));
                var response = OperationsDtoMapper.Operation(created);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.OperationId,
                    created.UpdatedAt);
                var location = $"{RoutePrefix}/{created.OperationId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(response),
                    location,
                    created.OperationId);
                return OperationsEndpointSupport.Json(response, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/{operationId}", (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var operation = store.GetOperation(scope.OrganizationId, operationId);
                if (operation is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    operation.OperationId,
                    operation.UpdatedAt);
                return OperationsEndpointSupport.Json(OperationsDtoMapper.Operation(operation));
            });
        });

        group.MapPatch("/{operationId}", async (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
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

            if (audit.Preflight() is { } unavailable)
            {
                return OperationsProblems.ServiceUnavailable(context);
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetOperation(scope.OrganizationId, operationId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        current.OperationId,
                        current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var input = new OperationUpdateInput(
                    OperationsEndpointSupport.OptionalString(body, "title"),
                    PatchText(body, "description"),
                    OperationsEndpointSupport.OptionalString(body, "priority"),
                    PatchText(body, "coordinatorUserId"),
                    PatchText(body, "partyId"),
                    OperationsEndpointSupport.OptionalObject(body, "fields"));
                OperationsEndpointSupport.ValidateCoordinator(rbac, scope, input.CoordinatorUserId);
                var actor = OperationsEndpointSupport.Actor(context);
                var result = store.UpdateOperation(
                    scope.OrganizationId,
                    operationId,
                    input,
                    expected,
                    actor,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                if (result.Changed)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.OperationUpdated,
                            scope.OrganizationId,
                            "update",
                            "operation",
                            operationId,
                            new Dictionary<string, object?>
                            {
                                ["operationId"] = operationId,
                                ["changedFields"] = result.ChangedFields,
                            }),
                        rollback: () => store.RestoreOperation(result.Previous, result.TimelineId));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    result.Current.OperationId,
                    result.Current.UpdatedAt);
                return OperationsEndpointSupport.Json(OperationsDtoMapper.Operation(result.Current));
            });
        });

        group.MapPost("/{operationId}/transition", (string operationId, HttpContext context) =>
            TransitionOperation(context, operationId, store, rbac, audit));

        group.MapPost("/{operationId}/close", (string operationId, HttpContext context) =>
            CloseOperation(context, operationId, store, rbac, audit));

        group.MapPost("/{operationId}/cancel", (string operationId, HttpContext context) =>
            CancelOperation(context, operationId, store, rbac, audit));

        group.MapGet("/{operationId}/timeline", (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var query = context.Request.Query;
                var page = store.ListTimelinePage(
                    scope.OrganizationId,
                    operationId,
                    ParseQueryInt(query["limit"].ToString(), 100, "limit"),
                    ParseQueryCursor(query["cursor"].ToString()));
                return OperationsEndpointSupport.Json(new
                {
                    items = page.Items.Select(OperationsDtoMapper.Timeline).ToArray(),
                    nextCursor = page.NextCursor,
                });
            });
        });

        group.MapGet("/{operationId}/links", (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                return OperationsEndpointSupport.Json(new
                {
                    items = store.ListOperationLinks(scope.OrganizationId, operationId),
                });
            });
        });

        group.MapPost("/{operationId}/links", async (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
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

            if (audit.Preflight() is { } unavailable)
            {
                return OperationsProblems.ServiceUnavailable(context);
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var relation = OperationsEndpointSupport.OptionalString(body, "relation")
                    ?? string.Empty;
                var targetType = OperationsEndpointSupport.OptionalString(body, "targetType")
                    ?? string.Empty;
                var targetId = OperationsEndpointSupport.OptionalString(body, "targetId")
                    ?? string.Empty;
                var normalized = OperationsStore.NormalizeOperationLinkInput(
                    relation,
                    targetType,
                    targetId);
                var targetVersion = OperationsStore.NormalizeLinkTargetVersion(
                    normalized.TargetType,
                    OperationsEndpointSupport.OptionalInt(body, "targetVersion"));
                if (!resolver.TargetExists(
                        scope,
                        normalized.TargetType,
                        normalized.TargetId,
                        targetVersion))
                {
                    return OperationsProblems.NotFound(
                        context,
                        normalized.TargetType,
                        normalized.TargetId);
                }

                var actor = OperationsEndpointSupport.Actor(context);
                var result = store.CreateOperationLink(
                    scope.OrganizationId,
                    operationId,
                    normalized.Relation,
                    normalized.TargetType,
                    normalized.TargetId,
                    actor.Id,
                    actor,
                    DateTimeOffset.UtcNow,
                    targetVersion);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var link = result.Link;
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = link.LinkId,
                    ["sourceType"] = link.SourceType,
                    ["sourceId"] = link.SourceId,
                    ["targetType"] = link.TargetType,
                    ["targetId"] = link.TargetId,
                    ["relation"] = link.Relation,
                };
                if (link.TargetVersion is not null)
                {
                    metadata["targetVersion"] = link.TargetVersion;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.OperationLinkCreated,
                        scope.OrganizationId,
                        "link",
                        "operation_link",
                        link.LinkId,
                        metadata),
                    rollback: () => store.DeleteCreatedOperationLink(
                        scope.OrganizationId,
                        link.LinkId,
                        result.TimelineId));
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(link),
                    resourceId: link.LinkId);
                return OperationsEndpointSupport.Json(link, StatusCodes.Status201Created);
            });
        });

        group.MapDelete("/{operationId}/links/{linkId}", async (string operationId, string linkId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
                    out var scope, out var error))
            {
                return error!;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: true, out var body, out var parseError))
            {
                return parseError!;
            }

            if (audit.Preflight() is { } unavailable)
            {
                return OperationsProblems.ServiceUnavailable(context);
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var reasonCode = OperationsEndpointSupport.OptionalString(body, "reasonCode");
                var actor = OperationsEndpointSupport.Actor(context);
                var result = store.RemoveOperationLink(
                    scope.OrganizationId,
                    operationId,
                    linkId,
                    reasonCode,
                    actor,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return Results.NoContent();
                }

                var previous = result.Previous;
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = previous.LinkId,
                    ["sourceType"] = previous.SourceType,
                    ["sourceId"] = previous.SourceId,
                    ["targetType"] = previous.TargetType,
                    ["targetId"] = previous.TargetId,
                    ["relation"] = previous.Relation,
                };
                if (previous.TargetVersion is not null)
                {
                    metadata["targetVersion"] = previous.TargetVersion;
                }

                if (!string.IsNullOrWhiteSpace(reasonCode))
                {
                    metadata["reasonCode"] = reasonCode.Trim();
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.OperationLinkRemoved,
                        scope.OrganizationId,
                        "unlink",
                        "operation_link",
                        previous.LinkId,
                        metadata),
                    rollback: () => store.RestoreOperationLink(previous, result.TimelineId));
                return Results.NoContent();
            });
        });
    }

    private static async Task<IResult> TransitionOperation(
        HttpContext context,
        string operationId,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsWrite,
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

        if (audit.Preflight() is { } unavailable)
        {
            return OperationsProblems.ServiceUnavailable(context);
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            var current = store.GetOperation(scope.OrganizationId, operationId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            if (OperationsEndpointSupport.CheckIfMatch(
                    context,
                    current.OperationId,
                    current.UpdatedAt,
                    out var expected) is { } precondition)
            {
                return precondition;
            }

            var targetState = OperationsEndpointSupport.OptionalString(body, "state");
            var result = store.TransitionOperation(
                scope.OrganizationId,
                operationId,
                targetState,
                expected,
                OperationsEndpointSupport.Actor(context),
                DateTimeOffset.UtcNow);
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationUpdated,
                    scope.OrganizationId,
                    "transition",
                    "operation",
                    operationId,
                    new Dictionary<string, object?>
                    {
                        ["operationId"] = operationId,
                        ["changedFields"] = result.ChangedFields,
                        ["priorState"] = result.PriorState,
                        ["newState"] = result.NewState,
                    }),
                rollback: () => store.RestoreOperation(result.Previous, result.TimelineId));
            var response = OperationsDtoMapper.Operation(result.Current);
            context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                result.Current.OperationId,
                result.Current.UpdatedAt);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(response),
                resourceId: operationId);
            return OperationsEndpointSupport.Json(response);
        });
    }

    private static async Task<IResult> CloseOperation(
        HttpContext context,
        string operationId,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsWrite,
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

        if (audit.Preflight() is { } unavailable)
        {
            return OperationsProblems.ServiceUnavailable(context);
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            var current = store.GetOperation(scope.OrganizationId, operationId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            if (OperationsEndpointSupport.CheckIfMatch(
                    context,
                    current.OperationId,
                    current.UpdatedAt,
                    out var expected) is { } precondition)
            {
                return precondition;
            }

            var outcomeCode = OperationsEndpointSupport.OptionalString(body, "outcomeCode");
            var result = store.CloseOperation(
                scope.OrganizationId,
                operationId,
                outcomeCode,
                expected,
                OperationsEndpointSupport.Actor(context),
                DateTimeOffset.UtcNow);
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            var metadata = new Dictionary<string, object?>
            {
                ["operationId"] = operationId,
                ["priorState"] = result.PriorState,
                ["state"] = OperationStates.Closed,
            };
            if (result.Current.OutcomeCode is not null)
            {
                metadata["outcomeCode"] = result.Current.OutcomeCode;
            }

            audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationClosed,
                    scope.OrganizationId,
                    "close",
                    "operation",
                    operationId,
                    metadata),
                rollback: () => store.RestoreOperation(result.Previous, result.TimelineId));
            var response = OperationsDtoMapper.Operation(result.Current);
            context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                result.Current.OperationId,
                result.Current.UpdatedAt);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(response),
                resourceId: operationId);
            return OperationsEndpointSupport.Json(response);
        });
    }

    private static async Task<IResult> CancelOperation(
        HttpContext context,
        string operationId,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsWrite,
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

        if (audit.Preflight() is { } unavailable)
        {
            return OperationsProblems.ServiceUnavailable(context);
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            var current = store.GetOperation(scope.OrganizationId, operationId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            if (OperationsEndpointSupport.CheckIfMatch(
                    context,
                    current.OperationId,
                    current.UpdatedAt,
                    out var expected) is { } precondition)
            {
                return precondition;
            }

            var reasonCode = OperationsEndpointSupport.OptionalString(body, "reasonCode");
            var result = store.CancelOperation(
                scope.OrganizationId,
                operationId,
                reasonCode,
                expected,
                OperationsEndpointSupport.Actor(context),
                DateTimeOffset.UtcNow);
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationCancelled,
                    scope.OrganizationId,
                    "cancel",
                    "operation",
                    operationId,
                    new Dictionary<string, object?>
                    {
                        ["operationId"] = operationId,
                        ["priorState"] = result.PriorState,
                        ["reasonCode"] = result.Current.CancellationReasonCode!,
                    }),
                rollback: () => store.RestoreOperation(result.Previous, result.TimelineId));
            var response = OperationsDtoMapper.Operation(result.Current);
            context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                result.Current.OperationId,
                result.Current.UpdatedAt);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(response),
                resourceId: operationId);
            return OperationsEndpointSupport.Json(response);
        });
    }

    private static string? PatchText(System.Text.Json.JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == System.Text.Json.JsonValueKind.Null)
        {
            return string.Empty;
        }

        if (value.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string or null.");
        }

        return value.GetString() ?? string.Empty;
    }
}
