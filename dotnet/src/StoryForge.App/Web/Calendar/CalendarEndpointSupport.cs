using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarScopeContext(
    string OrganizationId,
    RbacPrincipal Principal);

/// <summary>
/// Shared request, identity, Problem Details, ETag/If-Match and idempotency
/// conventions for the platform calendar API. Calendar routes accept only
/// human identities in the caller's active organization; keyed idempotency
/// entries are scoped by organization and principal.
/// </summary>
internal static class CalendarEndpointSupport
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxRequestBytes = 131072;

    public static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };

    public static bool TryResolveScope(
        HttpContext context,
        RbacService rbac,
        string permission,
        out CalendarScopeContext scope,
        out IResult? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rbac);
        scope = null!;
        error = null;
        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            error = CalendarProblems.Unauthorized(context);
            return false;
        }

        var principal = RbacPrincipal.From(identity);
        if (!principal.IsUser)
        {
            error = CalendarProblems.Forbidden(
                context,
                "calendar.human_only",
                "Calendar routes are for human users only.");
            return false;
        }

        if (!rbac.IsActive(principal))
        {
            error = CalendarProblems.Forbidden(
                context,
                "calendar.inactive",
                "The user account is not active.");
            return false;
        }

        var organizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null || !rbac.HasAnyPermission(principal, permission))
        {
            error = CalendarProblems.Forbidden(context);
            return false;
        }

        scope = new CalendarScopeContext(organizationId, principal);
        return true;
    }

    public static IResult? RequireIdempotencyKey(HttpContext context, out string key)
    {
        key = context.Request.Headers[IdempotencyHeader].ToString().Trim();
        if (IsValidIdempotencyKey(key))
        {
            return null;
        }

        key = string.Empty;
        return CalendarProblems.Create(
            context,
            StatusCodes.Status400BadRequest,
            "calendar.idempotency-key-required",
            "Invalid calendar request",
            "A valid Idempotency-Key header is required.",
            [new CalendarFieldError("Idempotency-Key", "A valid Idempotency-Key header is required.")]);
    }

    public static string ScopedIdempotencyKey(
        CalendarScopeContext scope,
        HttpContext context,
        string key) =>
        $"{scope.OrganizationId.Length}:{scope.OrganizationId}|{scope.Principal.Id}|"
        + $"{context.Request.Method}|{context.Request.Path.Value}|{key}";

    public static IResult FromDecision(HttpContext context, CalendarAccessDecision decision) =>
        decision.Outcome switch
        {
            CalendarAccessOutcome.Forbidden => CalendarProblems.Forbidden(context, decision.Code),
            _ => CalendarProblems.NotFound(context, decision.Code),
        };

    public static string Fingerprint(HttpContext context, byte[] body) =>
        IdempotencyStore.Fingerprint(
            context.Request.Method,
            context.Request.Path.Value ?? string.Empty,
            body);

    public static async Task<(byte[]? Body, IResult? Error)> ReadBodyAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Request.ContentLength is > MaxRequestBytes)
        {
            return (null, PayloadTooLarge(context));
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted)
            .ConfigureAwait(false);
        if (buffer.Length > MaxRequestBytes)
        {
            return (null, PayloadTooLarge(context));
        }

        return (buffer.ToArray(), null);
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
                error = CalendarProblems.Validation(
                    context,
                    "A JSON object request body is required.",
                    field: "body");
                return false;
            }

            using var empty = JsonDocument.Parse("{}");
            element = empty.RootElement.Clone();
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(
                body,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 16,
                });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = CalendarProblems.Validation(
                    context,
                    "The request body must be a JSON object.",
                    field: "body");
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            error = CalendarProblems.Validation(
                context,
                "The request body must be a valid JSON object.",
                field: "body");
            return false;
        }
    }

    public static IResult? TryReplay(
        HttpContext context,
        IdempotencyStore store,
        string scopedKey,
        byte[] body,
        out string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        fingerprint = Fingerprint(context, body);
        if (!store.TryGet(scopedKey, out var stored))
        {
            return null;
        }

        if (!string.Equals(stored.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return CalendarProblems.Conflict(
                context,
                "calendar.idempotency-conflict",
                "The Idempotency-Key was already used for a different request.");
        }

        context.Response.Headers["Idempotency-Replayed"] = "true";
        if (!string.IsNullOrWhiteSpace(stored.Location))
        {
            context.Response.Headers.Location = stored.Location;
        }

        if (!string.IsNullOrWhiteSpace(stored.ETag))
        {
            context.Response.Headers.ETag = stored.ETag;
        }

        return Results.Text(
            Encoding.UTF8.GetString(stored.Body),
            stored.ContentType ?? "application/json; charset=utf-8",
            Encoding.UTF8,
            stored.StatusCode);
    }

    public static IResult Complete(
        HttpContext context,
        IdempotencyStore store,
        string scopedKey,
        string fingerprint,
        int status,
        object response,
        string? location = null,
        string? etag = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(response);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
        store.Store(
            scopedKey,
            fingerprint,
            status,
            "application/json; charset=utf-8",
            location,
            bytes,
            etag);
        if (!string.IsNullOrWhiteSpace(location))
        {
            context.Response.Headers.Location = location;
        }

        if (!string.IsNullOrWhiteSpace(etag))
        {
            context.Response.Headers.ETag = etag;
        }

        return Results.Text(
            Encoding.UTF8.GetString(bytes),
            "application/json; charset=utf-8",
            Encoding.UTF8,
            status);
    }

    public static string CalendarEtag(string calendarId, int version) =>
        $"\"{calendarId}-v{version}\"";

    public static string EventEtag(string eventId, int version) =>
        $"\"{eventId}-v{version}\"";

    public static IResult? CheckIfMatch(HttpContext context, string currentEtag)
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
            value == "*" || string.Equals(value, currentEtag, StringComparison.Ordinal))
            ? null
            : CalendarProblems.PreconditionFailed(context);
    }

    public static IResult Execute(HttpContext context, Func<IResult> action)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            return action();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return CalendarProblems.FromException(context, exception);
        }
    }

    public static async Task<IResult> ExecuteAsync(
        HttpContext context,
        Func<Task<IResult>> action)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return CalendarProblems.FromException(context, exception);
        }
    }

    public static IResult CalendarResult(HttpContext context, CalendarRecord calendar, int status = 200)
    {
        var etag = CalendarEtag(calendar.CalendarId, calendar.Version);
        context.Response.Headers.ETag = etag;
        return Results.Json(
            CalendarDtoMapper.Calendar(calendar),
            JsonOptions,
            statusCode: status);
    }

    public static IResult EventResult(HttpContext context, CalendarEventRecord calendarEvent, int status = 200)
    {
        var etag = EventEtag(calendarEvent.EventId, calendarEvent.Version);
        context.Response.Headers.ETag = etag;
        return Results.Json(
            CalendarDtoMapper.Event(calendarEvent),
            JsonOptions,
            statusCode: status);
    }

    private static IResult PayloadTooLarge(HttpContext context) =>
        CalendarProblems.Create(
            context,
            StatusCodes.Status413PayloadTooLarge,
            "calendar.payload-too-large",
            "Calendar request too large",
            "The calendar request body is too large.");

    private static bool IsValidIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > CalendarLimits.MaxIdempotencyKeyLength)
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':');
    }
}
