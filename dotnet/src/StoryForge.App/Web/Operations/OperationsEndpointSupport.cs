using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>The organization scope resolved for an operations request.</summary>
internal sealed record OperationsScope(string OrganizationId, RbacPrincipal Principal);

/// <summary>
/// Shared organization isolation, permission, error and idempotency conventions
/// for operations routes. Handlers never accept an owning organization id from
/// the client; the active caller or bound service identity decides it.
/// </summary>
internal static class OperationsEndpointSupport
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 128;

    public static bool TryResolveScope(
        HttpContext context,
        RbacService rbac,
        string permission,
        out OperationsScope scope,
        out IResult? error,
        bool humanOnly = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        scope = null!;
        error = null;

        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            error = OperationsProblems.Unauthorized(context);
            return false;
        }

        var principal = RbacPrincipal.From(identity);
        if (!rbac.IsActive(principal)
            || (humanOnly && !principal.IsUser))
        {
            error = OperationsProblems.Forbidden(context);
            return false;
        }

        var organizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null || !rbac.HasAnyPermission(principal, permission))
        {
            error = OperationsProblems.Forbidden(context);
            return false;
        }

        scope = new OperationsScope(organizationId, principal);
        return true;
    }

    /// <summary>
    /// Returns 404 when a stored resource is missing or belongs to another
    /// organization, so cross-organization ids never disclose existence.
    /// </summary>
    public static IResult? EnsureOwned(
        HttpContext context,
        OperationsScope scope,
        string? resourceOrganizationId,
        string resourceType,
        string resourceId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceType);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        if (string.IsNullOrWhiteSpace(resourceOrganizationId)
            || !string.Equals(
                resourceOrganizationId,
                scope.OrganizationId,
                StringComparison.Ordinal))
        {
            return OperationsProblems.NotFound(context, resourceType, resourceId);
        }

        return null;
    }

    public static IResult? RequireIdempotencyKey(HttpContext context, out string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        key = context.Request.Headers[IdempotencyHeader].ToString();
        if (IsValidIdempotencyKey(key))
        {
            return null;
        }

        key = string.Empty;
        return OperationsProblems.BadRequest(
            context,
            "operations.idempotency-key-required",
            "A valid Idempotency-Key header is required.");
    }

    public static string Fingerprint(HttpRequest request, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(body);
        return IdempotencyStore.Fingerprint(
            request.Method,
            request.Path.Value ?? string.Empty,
            body);
    }

    public static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted)
            .ConfigureAwait(false);
        return buffer.ToArray();
    }

    public static bool TryParseObject(
        HttpContext context,
        byte[] body,
        bool allowEmpty,
        out JsonElement element,
        out IResult? error)
    {
        element = default;
        error = null;
        if (body.Length == 0)
        {
            if (!allowEmpty)
            {
                error = OperationsProblems.BadRequest(
                    context,
                    "operations.invalid-json",
                    "A JSON object request body is required.");
                return false;
            }

            element = OperationsDtoMapper.ParseJson("{}");
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = OperationsProblems.BadRequest(
                    context,
                    "operations.invalid-json",
                    "The request body must be a JSON object.");
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            error = OperationsProblems.BadRequest(
                context,
                "operations.invalid-json",
                "The request body is not valid JSON.");
            return false;
        }
    }

    public static T? Deserialize<T>(JsonElement element)
        where T : class =>
        element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? null
            : JsonSerializer.Deserialize<T>(element.GetRawText(), OperationsJson.Options);

    public static string Serialize(object value) =>
        JsonSerializer.Serialize(value, OperationsJson.Options);

    public static string? OptionalString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string.");
        }

        return value.GetString();
    }

    public static int? OptionalInt(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return number;
    }

    public static JsonElement? OptionalObject(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        return value;
    }

    public static IResult Json(object value, int statusCode = StatusCodes.Status200OK) =>
        Results.Json(value, OperationsJson.Options, statusCode: statusCode);

    public static IResult Replay(HttpContext context, OperationsIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(record);
        context.Response.Headers["Idempotency-Replayed"] = "true";
        if (!string.IsNullOrWhiteSpace(record.ResponseLocation))
        {
            context.Response.Headers.Location = record.ResponseLocation;
        }

        return Results.Text(
            record.ResponseBody ?? string.Empty,
            record.ResponseContentType ?? "application/json; charset=utf-8",
            Encoding.UTF8,
            record.ResponseStatus);
    }

    public static IResult? TryReplay(
        HttpContext context,
        OperationsStore store,
        OperationsScope scope,
        string key,
        byte[] body)
    {
        var fingerprint = Fingerprint(context.Request, body);
        if (!store.TryGetIdempotency(scope.OrganizationId, key, out var stored))
        {
            return null;
        }

        if (!string.Equals(stored.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return OperationsProblems.IdempotencyConflict(context);
        }

        return Replay(context, stored);
    }

    public static void SaveIdempotency(
        OperationsStore store,
        OperationsScope scope,
        HttpContext context,
        string key,
        byte[] body,
        int status,
        string responseBody,
        string? location = null,
        string? resourceId = null)
    {
        store.SaveIdempotency(new OperationsIdempotencyRecord(
            scope.OrganizationId,
            key,
            Fingerprint(context.Request, body),
            status,
            "application/json; charset=utf-8",
            location,
            responseBody,
            resourceId,
            DateTimeOffset.UtcNow));
    }

    public static string Etag(string id, DateTimeOffset updatedAt) =>
        $"\"{id}-{updatedAt.UtcTicks}\"";

    public static string WorkItemEtag(string id, int version) =>
        $"\"{id}-v{version}\"";

    public static IResult? CheckIfMatchValue(HttpContext context, string current)
    {
        var header = context.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var candidates = header.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value);
        return candidates.Any(value =>
            value == "*" || string.Equals(value, current, StringComparison.Ordinal))
            ? null
            : OperationsProblems.PreconditionFailed(context);
    }

    public static IResult? CheckIfMatch(
        HttpContext context,
        string id,
        DateTimeOffset updatedAt,
        out DateTimeOffset? expectedUpdatedAt)
    {
        expectedUpdatedAt = null;
        var header = context.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var current = Etag(id, updatedAt);
        var candidates = header.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value);
        if (!candidates.Any(value => value == "*" || string.Equals(value, current, StringComparison.Ordinal)))
        {
            return OperationsProblems.PreconditionFailed(context);
        }

        expectedUpdatedAt = updatedAt;
        return null;
    }

    public static IResult Execute(
        HttpContext context,
        Func<IResult> action,
        Func<Exception, IResult?>? mapStoreFailure = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            return action();
        }
        catch (OperationsValidationException exception)
        {
            return OperationsProblems.Validation(context, exception.Message);
        }
        catch (OperationsNotFoundException exception)
        {
            return OperationsProblems.NotFound(
                context, exception.ResourceType, exception.ResourceId);
        }
        catch (OperationsConflictException exception)
        {
            if (exception is OperationsReservationConflictException reservationConflict)
            {
                return OperationsProblems.ReservationConflict(
                    context,
                    reservationConflict.FailingResourceId,
                    reservationConflict.CompetingReservationIds);
            }

            if (mapStoreFailure?.Invoke(exception) is { } mapped)
            {
                return mapped;
            }

            return OperationsProblems.Conflict(
                context,
                "operations.conflict",
                exception.Message);
        }
        catch (OperationsPreconditionFailedException exception)
        {
            if (mapStoreFailure?.Invoke(exception) is { } mapped)
            {
                return mapped;
            }

            return OperationsProblems.PreconditionFailed(context);
        }
        catch (ArgumentException exception)
        {
            return OperationsProblems.Validation(context, exception.Message);
        }
    }

    public static OperationsActor Actor(HttpContext context)
    {
        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            return new OperationsActor("anonymous", null);
        }

        var principal = RbacPrincipal.From(identity);
        return new OperationsActor(
            principal.IsService ? "service" : "human",
            principal.Id);
    }

    public static void ValidateCoordinator(
        RbacService rbac,
        OperationsScope scope,
        string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        var member = rbac.Store.GetOrganizationMembers(scope.OrganizationId)
            .FirstOrDefault(item =>
                string.Equals(item.UserId, userId, StringComparison.Ordinal));
        if (member is null
            || !string.Equals(member.Status, "active", StringComparison.Ordinal))
        {
            throw new OperationsValidationException(
                "coordinatorUserId must be an active member of the organization.");
        }
    }

    private static bool IsValidIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdempotencyKeyLength)
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':');
    }
}
