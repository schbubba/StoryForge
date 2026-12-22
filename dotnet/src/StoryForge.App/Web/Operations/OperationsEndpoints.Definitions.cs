using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapDefinitions(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        OperationsSampleCatalog catalog,
        OperationsSampleImporter importer)
    {
        group.MapGet("/operation-types", (string? state, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(
                context,
                () => OperationsEndpointSupport.Json(
                    new { items = store.ListOperationTypes(scope.OrganizationId, state) }));
        });

        group.MapPost("/operation-types", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsManage,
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
                var typeKey = OperationsEndpointSupport.OptionalString(body, "typeKey");
                var label = OperationsEndpointSupport.OptionalString(body, "label");
                var description = OperationsEndpointSupport.OptionalString(body, "description");
                var schemaElement = OperationsEndpointSupport.OptionalObject(body, "schema")
                    ?? throw new OperationsValidationException("schema is required.");
                var schema = OperationsEndpointSupport.Deserialize<OperationTypeDefinitionSchema>(schemaElement)
                    ?? throw new OperationsValidationException("schema is required.");
                var created = store.CreateOperationTypeDraft(
                    scope.OrganizationId,
                    new OperationTypeDefinitionDraft(typeKey ?? string.Empty, label ?? string.Empty, description, schema),
                    DateTimeOffset.UtcNow);
                var location = $"{RoutePrefix}/operation-types/{created.TypeKey}?version={created.Version}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(created),
                    location,
                    created.TypeKey);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/operation-types/{typeKey}", (string typeKey, int? version, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var definition = store.GetOperationType(scope.OrganizationId, typeKey, version);
                return definition is null
                    ? OperationsProblems.NotFound(context, "operation type", typeKey)
                    : OperationsEndpointSupport.Json(definition);
            });
        });

        group.MapPost("/operation-types/{typeKey}/publish",
            (string typeKey, HttpContext context) =>
                PublishDefinition(
                    context, store, rbac, audit,
                    typeKey, OperationsDefinitionKinds.OperationType));

        group.MapPost("/operation-types/{typeKey}/disable",
            (string typeKey, HttpContext context) =>
                DisableDefinition(
                    context, store, rbac, audit,
                    typeKey, OperationsDefinitionKinds.OperationType));

        group.MapGet("/record-types", (string? state, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(
                context,
                () => OperationsEndpointSupport.Json(
                    new { items = store.ListRecordTypes(scope.OrganizationId, state) }));
        });

        group.MapPost("/record-types", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsManage,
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
                var typeKey = OperationsEndpointSupport.OptionalString(body, "typeKey");
                var label = OperationsEndpointSupport.OptionalString(body, "label");
                var description = OperationsEndpointSupport.OptionalString(body, "description");
                var schemaElement = OperationsEndpointSupport.OptionalObject(body, "schema")
                    ?? throw new OperationsValidationException("schema is required.");
                var schema = OperationsEndpointSupport.Deserialize<RecordTypeDefinitionSchema>(schemaElement)
                    ?? throw new OperationsValidationException("schema is required.");
                var created = store.CreateRecordTypeDraft(
                    scope.OrganizationId,
                    new RecordTypeDefinitionDraft(typeKey ?? string.Empty, label ?? string.Empty, description, schema),
                    DateTimeOffset.UtcNow);
                var location = $"{RoutePrefix}/record-types/{created.TypeKey}?version={created.Version}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(created),
                    location,
                    created.TypeKey);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/record-types/{typeKey}", (string typeKey, int? version, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var definition = store.GetRecordType(scope.OrganizationId, typeKey, version);
                return definition is null
                    ? OperationsProblems.NotFound(context, "record type", typeKey)
                    : OperationsEndpointSupport.Json(definition);
            });
        });

        group.MapPost("/record-types/{typeKey}/publish",
            (string typeKey, HttpContext context) =>
                PublishDefinition(
                    context, store, rbac, audit,
                    typeKey, OperationsDefinitionKinds.RecordType));

        group.MapPost("/record-types/{typeKey}/disable",
            (string typeKey, HttpContext context) =>
                DisableDefinition(
                    context, store, rbac, audit,
                    typeKey, OperationsDefinitionKinds.RecordType));

        group.MapGet("/definition-samples", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsRead,
                    out _, out var error, humanOnly: true))
            {
                return error!;
            }

            return OperationsEndpointSupport.Json(new { samples = catalog.List() });
        });

        group.MapPost("/definition-samples/import", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDefinitionsManage,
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
                var sampleKey = OperationsEndpointSupport.OptionalString(body, "sampleKey");
                var version = OperationsEndpointSupport.OptionalString(body, "version");
                var sample = catalog.Find(sampleKey, version)
                    ?? throw new OperationsValidationException(
                        "The requested definition sample was not found.");
                var result = importer.Import(scope, sample, context);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(result),
                    resourceId: sample.SampleKey);
                return OperationsEndpointSupport.Json(result);
            });
        });
    }

    private static async Task<IResult> PublishDefinition(
        HttpContext context,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        string typeKey,
        string definitionKind)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsDefinitionsManage,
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
            var version = OperationsEndpointSupport.OptionalInt(body, "version");
            var previous = definitionKind == OperationsDefinitionKinds.OperationType
                ? store.GetOperationType(scope.OrganizationId, typeKey, version) as object
                : store.GetRecordType(scope.OrganizationId, typeKey, version);
            if (previous is null)
            {
                return OperationsProblems.NotFound(context, "definition", typeKey);
            }

            var now = DateTimeOffset.UtcNow;
            OperationTypeVersionRecord? publishedOperation = null;
            RecordTypeVersionRecord? publishedRecord = null;
            int publishedVersion;
            if (definitionKind == OperationsDefinitionKinds.OperationType)
            {
                publishedOperation = store.PublishOperationType(
                    scope.OrganizationId, typeKey, version, now);
                if (publishedOperation is null)
                {
                    return OperationsProblems.NotFound(context, "definition", typeKey);
                }

                publishedVersion = publishedOperation.Version;
            }
            else
            {
                publishedRecord = store.PublishRecordType(
                    scope.OrganizationId, typeKey, version, now);
                if (publishedRecord is null)
                {
                    return OperationsProblems.NotFound(context, "definition", typeKey);
                }

                publishedVersion = publishedRecord.Version;
            }

            var prior = definitionKind == OperationsDefinitionKinds.OperationType
                ? (OperationTypeVersionRecord)previous
                : null;
            var priorRecord = definitionKind == OperationsDefinitionKinds.RecordType
                ? (RecordTypeVersionRecord)previous
                : null;
            audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationsDefinitionPublished,
                    scope.OrganizationId,
                    "publish",
                    "operations_definition",
                    $"{definitionKind}:{typeKey}",
                    new Dictionary<string, object?>
                    {
                        ["definitionKind"] = definitionKind,
                        ["typeKey"] = typeKey,
                        ["version"] = publishedVersion,
                        ["state"] = OperationsDefinitionStates.Published,
                    }),
                rollback: () => store.RestoreDefinitionState(
                    scope.OrganizationId,
                    definitionKind,
                    typeKey,
                    publishedVersion,
                    OperationsDefinitionStates.Draft,
                    prior?.UpdatedAt ?? priorRecord?.UpdatedAt ?? now,
                    prior?.PublishedAt ?? priorRecord?.PublishedAt,
                    prior?.DisabledAt ?? priorRecord?.DisabledAt));
            object response = definitionKind == OperationsDefinitionKinds.OperationType
                ? publishedOperation!
                : publishedRecord!;
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(response),
                resourceId: typeKey);
            return OperationsEndpointSupport.Json(response);
        });
    }

    private static async Task<IResult> DisableDefinition(
        HttpContext context,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        string typeKey,
        string definitionKind)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsDefinitionsManage,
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
            var version = OperationsEndpointSupport.OptionalInt(body, "version");
            var previous = definitionKind == OperationsDefinitionKinds.OperationType
                ? store.GetOperationType(scope.OrganizationId, typeKey, version) as object
                : store.GetRecordType(scope.OrganizationId, typeKey, version);
            if (previous is null)
            {
                return OperationsProblems.NotFound(context, "definition", typeKey);
            }

            var now = DateTimeOffset.UtcNow;
            OperationTypeVersionRecord? disabledOperation = null;
            RecordTypeVersionRecord? disabledRecord = null;
            int disabledVersion;
            if (definitionKind == OperationsDefinitionKinds.OperationType)
            {
                disabledOperation = store.DisableOperationType(
                    scope.OrganizationId, typeKey, version, now);
                if (disabledOperation is null)
                {
                    return OperationsProblems.NotFound(context, "definition", typeKey);
                }

                disabledVersion = disabledOperation.Version;
            }
            else
            {
                disabledRecord = store.DisableRecordType(
                    scope.OrganizationId, typeKey, version, now);
                if (disabledRecord is null)
                {
                    return OperationsProblems.NotFound(context, "definition", typeKey);
                }

                disabledVersion = disabledRecord.Version;
            }

            var prior = definitionKind == OperationsDefinitionKinds.OperationType
                ? (OperationTypeVersionRecord)previous
                : null;
            var priorRecord = definitionKind == OperationsDefinitionKinds.RecordType
                ? (RecordTypeVersionRecord)previous
                : null;
            audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationsDefinitionDisabled,
                    scope.OrganizationId,
                    "disable",
                    "operations_definition",
                    $"{definitionKind}:{typeKey}",
                    new Dictionary<string, object?>
                    {
                        ["definitionKind"] = definitionKind,
                        ["typeKey"] = typeKey,
                        ["version"] = disabledVersion,
                        ["priorState"] = OperationsDefinitionStates.Published,
                        ["newState"] = OperationsDefinitionStates.Disabled,
                    }),
                rollback: () => store.RestoreDefinitionState(
                    scope.OrganizationId,
                    definitionKind,
                    typeKey,
                    disabledVersion,
                    OperationsDefinitionStates.Published,
                    prior?.UpdatedAt ?? priorRecord?.UpdatedAt ?? now,
                    prior?.PublishedAt ?? priorRecord?.PublishedAt,
                    prior?.DisabledAt ?? priorRecord?.DisabledAt));
            object response = definitionKind == OperationsDefinitionKinds.OperationType
                ? disabledOperation!
                : disabledRecord!;
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(response),
                resourceId: typeKey);
            return OperationsEndpointSupport.Json(response);
        });
    }
}
