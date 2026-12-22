using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapCommitments(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        _ = audit;
        group.MapGet("/{operationId}/commitments",
            (string operationId, string? state, HttpContext context) =>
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
                        items = store.ListCommitments(scope.OrganizationId, operationId, state),
                    });
                });
            });

        group.MapPost("/{operationId}/commitments", async (string operationId, HttpContext context) =>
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

                var kind = OperationsEndpointSupport.OptionalString(body, "kind");
                var title = OperationsEndpointSupport.OptionalString(body, "title");
                var dueAt = OptionalDateTime(body, "dueAt");
                var windowStart = OptionalDateTime(body, "serviceWindowStart");
                var windowEnd = OptionalDateTime(body, "serviceWindowEnd");
                var timeZone = OperationsEndpointSupport.OptionalString(body, "timeZone");
                var partyId = OperationsEndpointSupport.OptionalString(body, "responsiblePartyId");
                var calendarId = OperationsEndpointSupport.OptionalString(body, "calendarId");
                var deadlineKind = OperationsEndpointSupport.OptionalString(body, "deadlineKind");
                var deadlineAmount = OperationsEndpointSupport.OptionalInt(body, "deadlineAmount");
                var result = store.CreateCommitment(
                    scope.OrganizationId,
                    operationId,
                    kind,
                    title,
                    dueAt,
                    windowStart,
                    windowEnd,
                    timeZone,
                    partyId,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow,
                    calendarId,
                    deadlineKind,
                    deadlineAmount);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var created = result.Current;
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.CommitmentId,
                    created.UpdatedAt);
                var location = $"{RoutePrefix}/{operationId}/commitments/{created.CommitmentId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(created),
                    location,
                    created.CommitmentId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/{operationId}/commitments/{commitmentId}",
            (string operationId, string commitmentId, HttpContext context) =>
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

                    var commitment = store.GetCommitment(
                        scope.OrganizationId,
                        operationId,
                        commitmentId);
                    if (commitment is null)
                    {
                        return OperationsProblems.NotFound(context, "commitment", commitmentId);
                    }

                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        commitment.CommitmentId,
                        commitment.UpdatedAt);
                    return OperationsEndpointSupport.Json(commitment);
                });
            });

        group.MapPatch("/{operationId}/commitments/{commitmentId}",
            async (string operationId, string commitmentId, HttpContext context) =>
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

                    var current = store.GetCommitment(
                        scope.OrganizationId,
                        operationId,
                        commitmentId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "commitment", commitmentId);
                    }

                    if (OperationsEndpointSupport.CheckIfMatch(
                            context,
                            current.CommitmentId,
                            current.UpdatedAt,
                            out var expected) is { } precondition)
                    {
                        return precondition;
                    }

                    var result = store.ChangeCommitmentDue(
                        scope.OrganizationId,
                        operationId,
                        commitmentId,
                        new CommitmentDueInput(
                            OptionalDateTime(body, "dueAt"),
                            OptionalDateTime(body, "serviceWindowStart"),
                            OptionalDateTime(body, "serviceWindowEnd"),
                            OperationsEndpointSupport.OptionalString(body, "timeZone"),
                            OperationsEndpointSupport.OptionalString(body, "calendarId"),
                            OperationsEndpointSupport.OptionalString(body, "deadlineKind"),
                            OperationsEndpointSupport.OptionalInt(body, "deadlineAmount")),
                        expected,
                        OperationsEndpointSupport.Actor(context),
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "commitment", commitmentId);
                    }

                    var updated = result.Current;
                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        updated.CommitmentId,
                        updated.UpdatedAt);
                    return OperationsEndpointSupport.Json(updated);
                });
            });

        group.MapPost("/{operationId}/commitments/{commitmentId}/fulfill",
            (string operationId, string commitmentId, HttpContext context) =>
                FulfillCommitment(context, operationId, commitmentId, store, rbac));

        group.MapPost("/{operationId}/commitments/{commitmentId}/cancel",
            (string operationId, string commitmentId, HttpContext context) =>
                CancelCommitment(context, operationId, commitmentId, store, rbac));
    }

    private static async Task<IResult> FulfillCommitment(
        HttpContext context,
        string operationId,
        string commitmentId,
        OperationsStore store,
        RbacService rbac)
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
                context, bodyBytes, allowEmpty: true, out _, out var parseError))
        {
            return parseError!;
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            if (store.GetOperation(scope.OrganizationId, operationId) is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            var current = store.GetCommitment(scope.OrganizationId, operationId, commitmentId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "commitment", commitmentId);
            }

            if (OperationsEndpointSupport.CheckIfMatch(
                    context,
                    current.CommitmentId,
                    current.UpdatedAt,
                    out var expected) is { } precondition)
            {
                return precondition;
            }

            var result = store.FulfillCommitment(
                scope.OrganizationId,
                operationId,
                commitmentId,
                expected,
                OperationsEndpointSupport.Actor(context),
                DateTimeOffset.UtcNow);
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "commitment", commitmentId);
            }

            var updated = result.Current;
            context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                updated.CommitmentId,
                updated.UpdatedAt);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(updated),
                resourceId: commitmentId);
            return OperationsEndpointSupport.Json(updated);
        });
    }

    private static async Task<IResult> CancelCommitment(
        HttpContext context,
        string operationId,
        string commitmentId,
        OperationsStore store,
        RbacService rbac)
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

        return OperationsEndpointSupport.Execute(context, () =>
        {
            if (store.GetOperation(scope.OrganizationId, operationId) is null)
            {
                return OperationsProblems.NotFound(context, "operation", operationId);
            }

            var current = store.GetCommitment(scope.OrganizationId, operationId, commitmentId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "commitment", commitmentId);
            }

            if (OperationsEndpointSupport.CheckIfMatch(
                    context,
                    current.CommitmentId,
                    current.UpdatedAt,
                    out var expected) is { } precondition)
            {
                return precondition;
            }

            var reasonCode = OperationsEndpointSupport.OptionalString(body, "reasonCode");
            var result = store.CancelCommitment(
                scope.OrganizationId,
                operationId,
                commitmentId,
                reasonCode,
                expected,
                OperationsEndpointSupport.Actor(context),
                DateTimeOffset.UtcNow);
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "commitment", commitmentId);
            }

            var updated = result.Current;
            context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                updated.CommitmentId,
                updated.UpdatedAt);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                OperationsEndpointSupport.Serialize(updated),
                resourceId: commitmentId);
            return OperationsEndpointSupport.Json(updated);
        });
    }

    private static DateTimeOffset? OptionalDateTime(JsonElement body, string name)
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
}
