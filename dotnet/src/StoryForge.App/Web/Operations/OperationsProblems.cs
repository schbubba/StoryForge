using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Operations;

/// <summary>RFC 9457 problem document for operations route outcomes.</summary>
internal sealed record OperationsProblemDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId);

internal sealed record OperationsReservationConflictDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId,
    string FailingResourceId,
    IReadOnlyList<string> CompetingReservationIds);

internal sealed record OperationsProblemWithCurrentDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId,
    object Current);

/// <summary>Shared error shape for operations route handlers.</summary>
internal static class OperationsProblems
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IResult Create(
        HttpContext context,
        int status,
        string code,
        string title,
        string detail)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        var type = "https://storyforge.local/problems/"
            + code.Replace('.', '-').Replace('_', '-');
        return Results.Json(
            new OperationsProblemDetails(
                type,
                title,
                status,
                code,
                detail,
                HostTraceContext.Current ?? context.TraceIdentifier),
            Json,
            "application/problem+json; charset=utf-8",
            status);
    }

    public static IResult Unauthorized(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status401Unauthorized,
            "operations.unauthorized",
            "Unauthorized",
            "Authentication required.");

    public static IResult Forbidden(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status403Forbidden,
            "operations.forbidden",
            "Forbidden",
            "You do not have permission to perform this action.");

    public static IResult NotFound(HttpContext context, string resourceType, string resourceId) =>
        Create(
            context,
            StatusCodes.Status404NotFound,
            "operations.not-found",
            "Not found",
            $"{resourceType} '{resourceId}' was not found.");

    public static IResult BadRequest(HttpContext context, string code, string detail) =>
        Create(
            context,
            StatusCodes.Status400BadRequest,
            code,
            "Bad request",
            detail);

    public static IResult Conflict(HttpContext context, string code, string detail) =>
        Create(
            context,
            StatusCodes.Status409Conflict,
            code,
            "Conflict",
            detail);

    public static IResult ReservationConflict(
        HttpContext context,
        string failingResourceId,
        IReadOnlyList<string> competingReservationIds) =>
        Results.Json(
            new OperationsReservationConflictDetails(
                "https://storyforge.local/problems/operations-reservation-conflict",
                "Reservation conflict",
                StatusCodes.Status409Conflict,
                "operations.reservation-conflict",
                "The requested reservation conflicts with another reservation or availability rule.",
                HostTraceContext.Current ?? context.TraceIdentifier,
                failingResourceId,
                competingReservationIds),
            Json,
            "application/problem+json; charset=utf-8",
            StatusCodes.Status409Conflict);

    public static IResult PreconditionFailed(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status412PreconditionFailed,
            "operations.precondition-failed",
            "Precondition failed",
            "The resource changed since it was read. Reload and try again.");

    public static IResult ConflictWithCurrent(
        HttpContext context,
        string detail,
        object current) =>
        WithCurrent(
            context,
            StatusCodes.Status409Conflict,
            "operations.conflict",
            "Conflict",
            detail,
            current);

    public static IResult PreconditionFailedWithCurrent(
        HttpContext context,
        object current) =>
        WithCurrent(
            context,
            StatusCodes.Status412PreconditionFailed,
            "operations.precondition-failed",
            "Precondition failed",
            "The resource changed since it was read. Reload and try again.",
            current);

    private static IResult WithCurrent(
        HttpContext context,
        int status,
        string code,
        string title,
        string detail,
        object current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var type = "https://storyforge.local/problems/"
            + code.Replace('.', '-').Replace('_', '-');
        return Results.Json(
            new OperationsProblemWithCurrentDetails(
                type,
                title,
                status,
                code,
                detail,
                HostTraceContext.Current ?? context.TraceIdentifier,
                current),
            Json,
            "application/problem+json; charset=utf-8",
            status);
    }

    public static IResult Validation(HttpContext context, string detail) =>
        BadRequest(context, "operations.validation", detail);

    public static IResult IdempotencyConflict(HttpContext context) =>
        Conflict(
            context,
            "operations.idempotency-conflict",
            "The Idempotency-Key was already used with a different request.");

    public static IResult ServiceUnavailable(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "operations.audit-unavailable",
            "Service unavailable",
            "The audit store is not available; the security-sensitive operation was refused.");
}
