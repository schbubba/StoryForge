using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarFieldError(string Field, string Message);

internal sealed record CalendarProblemDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<CalendarFieldError>? Errors = null);

internal static class CalendarProblems
{
    public const string ContentType = "application/problem+json";

    public static IResult Create(
        HttpContext context,
        int status,
        string code,
        string title,
        string detail,
        IReadOnlyList<CalendarFieldError>? errors = null) =>
        Results.Json(
            new CalendarProblemDetails(
                Type: $"https://storyforge.local/problems/{code.Replace('_', '-')}",
                Title: title,
                Status: status,
                Code: code,
                Detail: detail,
                TraceId: HostTraceContext.Current ?? context.TraceIdentifier,
                Errors: errors),
            statusCode: status,
            contentType: ContentType);

    public static IResult Validation(
        HttpContext context,
        string detail,
        string code = "calendar.validation-failed",
        string? field = null) =>
        Create(
            context,
            StatusCodes.Status400BadRequest,
            code,
            "Invalid calendar request",
            detail,
            field is null
                ? null
                : [new CalendarFieldError(field, detail)]);

    public static IResult Unauthorized(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status401Unauthorized,
            "calendar.unauthorized",
            "Authentication required",
            "Authentication is required for this calendar request.");

    public static IResult Forbidden(
        HttpContext context,
        string code = "calendar.forbidden",
        string? detail = null) =>
        Create(
            context,
            StatusCodes.Status403Forbidden,
            code,
            "Calendar request forbidden",
            detail ?? "You do not have permission to access this calendar resource.");

    public static IResult NotFound(HttpContext context, string code = "calendar.not-found") =>
        Create(
            context,
            StatusCodes.Status404NotFound,
            code,
            "Calendar resource not found",
            "The requested calendar resource was not found.");

    public static IResult Conflict(HttpContext context, string code, string detail) =>
        Create(
            context,
            StatusCodes.Status409Conflict,
            code,
            "Calendar conflict",
            detail);

    public static IResult PreconditionFailed(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status412PreconditionFailed,
            "calendar.precondition-failed",
            "Precondition failed",
            "The calendar resource changed since it was read. Reload it and try again.");

    public static IResult FromException(HttpContext context, Exception exception) =>
        exception switch
        {
            CalendarRequestException request => Create(
                context,
                request.Status,
                request.Code,
                request.Title,
                request.Detail,
                request.Field is null
                    ? request.Errors
                    : [new CalendarFieldError(request.Field, request.Detail)]),
            CalendarNotFoundException notFound => NotFound(context, SafeCode(notFound.Code)),
            CalendarValidationException validation => Validation(
                context,
                validation.Message,
                SafeCode(validation.Code),
                SafeValidationField(validation.Message)),
            CalendarConflictException conflict
                when string.Equals(
                    conflict.Code,
                    "calendar.event.version-conflict",
                    StringComparison.Ordinal)
                    || string.Equals(
                        conflict.Code,
                        "calendar.calendar.version-conflict",
                        StringComparison.Ordinal) =>
                PreconditionFailed(context),
            CalendarConflictException conflict => Conflict(
                context,
                SafeCode(conflict.Code),
                conflict.Message),
            AuditUnavailableException => Create(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "calendar.audit-unavailable",
                "Audit store unavailable",
                "The audit store is not available; the security-sensitive operation was refused."),
            ArgumentException validation => Validation(context, validation.Message),
            _ => Create(
                context,
                StatusCodes.Status500InternalServerError,
                "calendar.request-failed",
                "Calendar request failed",
                "The calendar request could not be completed."),
        };

    private static readonly IReadOnlySet<string> SafeFieldNames =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "calendarId", "projectId", "name", "description", "title", "location",
            "meetingUrl", "visibility", "status", "allDay", "startAt", "endAt",
            "startDate", "endDateExclusive", "timeZone", "recurrence", "reminders",
            "participants", "occurrenceKey", "replacementTime", "scope", "until",
            "interval", "count", "byDay", "frequency", "userId", "role", "response",
            "minutesBefore", "method",
        };

    private static string SafeCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? "calendar.validation-failed" : code;

    private static string? SafeValidationField(string message)
    {
        var trimmed = message.TrimStart();
        var end = 0;
        while (end < trimmed.Length
               && (char.IsAsciiLetterOrDigit(trimmed[end]) || trimmed[end] == '.'))
        {
            end++;
        }

        if (end == 0)
        {
            return null;
        }

        var token = trimmed[..end];
        if (SafeFieldNames.Contains(token))
        {
            return token;
        }

        var nested = token.Split('.').Last();
        return SafeFieldNames.Contains(nested) ? nested : null;
    }
}

/// <summary>An expected request failure with safe, bounded Problem Details.</summary>
internal sealed class CalendarRequestException : Exception
{
    public int Status { get; }

    public string Code { get; }

    public string Title { get; }

    public string Detail { get; }

    public string? Field { get; }

    public IReadOnlyList<CalendarFieldError>? Errors { get; }

    public CalendarRequestException(
        int status,
        string code,
        string title,
        string detail,
        string? field = null,
        IReadOnlyList<CalendarFieldError>? errors = null)
        : base(detail)
    {
        Status = status;
        Code = code;
        Title = title;
        Detail = detail;
        Field = field;
        Errors = errors;
    }

    public static CalendarRequestException Validation(string field, string detail) =>
        new(
            StatusCodes.Status400BadRequest,
            "calendar.validation-failed",
            "Invalid calendar request",
            detail,
            field: field);

    public static CalendarRequestException BadRequest(string detail) =>
        new(
            StatusCodes.Status400BadRequest,
            "calendar.validation-failed",
            "Invalid calendar request",
            detail);
}
