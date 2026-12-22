using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapRecords(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        _ = audit;
        group.MapGet("/{operationId}/records",
            (string operationId, string? recordTypeKey, string? state, int? limit, int? offset,
                string[]? field, string[]? value, HttpContext context) =>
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

                    var indexFilters = ParseRecordIndexFilters(field, value);
                    var records = store.ListRecords(
                        scope.OrganizationId,
                        operationId,
                        recordTypeKey,
                        state,
                        limit ?? 50,
                        offset ?? 0,
                        indexFilters);
                    return OperationsEndpointSupport.Json(new
                    {
                        items = records.Select(OperationsDtoMapper.Record).ToArray(),
                    });
                });
            });

        group.MapPost("/{operationId}/records", async (string operationId, HttpContext context) =>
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var recordTypeKey = OperationsEndpointSupport.OptionalString(body, "recordTypeKey")
                    ?? string.Empty;
                var typeVersion = OperationsEndpointSupport.OptionalInt(body, "typeVersion");
                var state = OperationsEndpointSupport.OptionalString(body, "state");
                var data = OperationsEndpointSupport.OptionalObject(body, "data");
                var relations = ParseRelations(body, out var hasRelations);
                _ = hasRelations;
                var owner = OperationsEndpointSupport.OptionalString(body, "ownerUserId");
                OperationsEndpointSupport.ValidateCoordinator(rbac, scope, owner);
                var result = store.CreateRecord(
                    scope.OrganizationId,
                    operationId,
                    recordTypeKey,
                    typeVersion,
                    state,
                    data,
                    relations,
                    owner,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var response = OperationsDtoMapper.Record(result.Snapshot);
                var record = result.Snapshot.Record;
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    record.RecordId,
                    record.UpdatedAt);
                var location = $"{RoutePrefix}/{operationId}/records/{record.RecordId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(response),
                    location,
                    record.RecordId);
                return OperationsEndpointSupport.Json(response, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/{operationId}/records/{recordId}",
            (string operationId, string recordId, HttpContext context) =>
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

                    var record = store.GetRecord(scope.OrganizationId, operationId, recordId);
                    if (record is null)
                    {
                        return OperationsProblems.NotFound(context, "record", recordId);
                    }

                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        record.Record.RecordId,
                        record.Record.UpdatedAt);
                    return OperationsEndpointSupport.Json(OperationsDtoMapper.Record(record));
                });
            });

        group.MapPatch("/{operationId}/records/{recordId}",
            async (string operationId, string recordId, HttpContext context) =>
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

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    if (store.GetOperation(scope.OrganizationId, operationId) is null)
                    {
                        return OperationsProblems.NotFound(context, "operation", operationId);
                    }

                    var current = store.GetRecord(scope.OrganizationId, operationId, recordId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "record", recordId);
                    }

                    if (OperationsEndpointSupport.CheckIfMatch(
                            context,
                            current.Record.RecordId,
                            current.Record.UpdatedAt,
                            out var expected) is { } precondition)
                    {
                        return precondition;
                    }

                    var data = HasProperty(body, "data")
                        ? ParseData(body)
                        : null;
                    var state = OperationsEndpointSupport.OptionalString(body, "state");
                    IReadOnlyList<RecordRelationInput>? relations = null;
                    if (HasProperty(body, "relations"))
                    {
                        relations = ParseRelations(body, out _);
                    }

                    var result = store.UpdateRecord(
                        scope.OrganizationId,
                        operationId,
                        recordId,
                        data,
                        state,
                        relations,
                        expected,
                        OperationsEndpointSupport.Actor(context),
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "record", recordId);
                    }

                    var updated = result.Current.Record;
                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        updated.RecordId,
                        updated.UpdatedAt);
                    return OperationsEndpointSupport.Json(
                        OperationsDtoMapper.Record(result.Current));
                });
            });
    }

    private static bool HasProperty(JsonElement body, string name) =>
        body.TryGetProperty(name, out _);

    private static IReadOnlyList<OperationsIndexFilter>? ParseRecordIndexFilters(
        string[]? field,
        string[]? value)
    {
        if (field is null && value is null)
        {
            return null;
        }

        if (field is null || value is null)
        {
            throw new OperationsValidationException(
                "Provide matching field and value query parameters for indexed filters.");
        }

        if (field.Length != value.Length)
        {
            throw new OperationsValidationException(
                "Provide one value query parameter for each field query parameter.");
        }

        var filters = new List<OperationsIndexFilter>();
        for (var index = 0; index < field.Length; index++)
        {
            filters.Add(new OperationsIndexFilter(
                field[index] ?? string.Empty,
                value[index] ?? string.Empty));
        }

        return filters;
    }

    private static JsonElement? ParseData(JsonElement body)
    {
        if (!body.TryGetProperty("data", out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return OperationsDtoMapper.ParseJson("{}");
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException("data must be a JSON object.");
        }

        return value;
    }

    private static IReadOnlyList<RecordRelationInput>? ParseRelations(
        JsonElement body,
        out bool hasRelations)
    {
        hasRelations = false;
        if (!body.TryGetProperty("relations", out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new OperationsValidationException("relations must be an array.");
        }

        hasRelations = true;
        var relations = new List<RecordRelationInput>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new OperationsValidationException(
                    "relations must contain JSON objects.");
            }

            relations.Add(new RecordRelationInput(
                OperationsEndpointSupport.OptionalString(item, "relation"),
                OperationsEndpointSupport.OptionalString(item, "targetType"),
                OperationsEndpointSupport.OptionalString(item, "targetId"),
                OperationsEndpointSupport.OptionalString(item, "targetTypeKey")));
        }

        return relations;
    }
}
