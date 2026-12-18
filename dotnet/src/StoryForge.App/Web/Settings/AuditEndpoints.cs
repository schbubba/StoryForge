using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>Controlled audit query, export, integrity and retention routes.</summary>
internal static class AuditEndpoints
{
    private static readonly JsonSerializerOptions Json = AuditContract.Json;

    public static void Map(WebApplication app, AuditTrail audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(audit);

        app.MapGet(
            "/api/audit/events",
            (HttpContext context, string? eventType, string? category, string? actorId,
                string? actorName, string? targetType, string? targetId, string? outcome,
                string? from, string? to, long? after, int? limit) =>
            {
                if (!TryBuildQuery(
                        eventType, category, actorId, actorName, targetType, targetId,
                        outcome, from, to, after, limit ?? 50, 200, out var query, out var error))
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(error!, []));
                }

                if (!audit.Enabled)
                {
                    return Unavailable();
                }

                try
                {
                    var response = audit.Service.Query(query!);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "audit.query",
                        "data_access",
                        "query",
                        "success",
                        "info",
                        "audit_events",
                        null,
                        new
                        {
                            filters = AuditQueryParser.Filters(query!),
                            returned = response.Count,
                        },
                        bestEffort: true);
                    return Results.Ok(response);
                }
                catch (AuditRequestException exception)
                {
                    return Failure(exception);
                }
                catch (AuditUnavailableException)
                {
                    return AuditEndpointSupport.Unavailable();
                }
            })
            .WithMetadata(new RequiredScope("audit-read"));

        app.MapGet(
            "/api/audit/events/{eventId}",
            (HttpContext context, string eventId) =>
            {
                if (!audit.Enabled)
                {
                    return Unavailable();
                }

                try
                {
                    var record = audit.Service.Get(eventId);
                    if (record is null)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            $"Audit event '{eventId}' was not found.",
                            []));
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "audit.read",
                        "data_access",
                        "read",
                        "success",
                        "info",
                        "audit_events",
                        eventId,
                        null,
                        bestEffort: true);
                    return Results.Ok(record);
                }
                catch (AuditUnavailableException)
                {
                    return AuditEndpointSupport.Unavailable();
                }
            })
            .WithMetadata(new RequiredScope("audit-read"));

        app.MapGet(
            "/api/audit/export",
            (HttpContext context, string? eventType, string? category, string? actorId,
                string? actorName, string? targetType, string? targetId, string? outcome,
                string? from, string? to, long? after, int? limit) =>
            {
                if (!TryBuildQuery(
                        eventType, category, actorId, actorName, targetType, targetId,
                        outcome, from, to, after, limit ?? 10000, 10000, out var query, out var error))
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(error!, []));
                }

                if (!audit.Enabled)
                {
                    return Unavailable();
                }

                try
                {
                    var rows = audit.Service.Export(query!, 10000);
                    var builder = new StringBuilder();
                    foreach (var row in rows)
                    {
                        builder.Append(JsonSerializer.Serialize(row, Json)).Append('\n');
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "audit.export",
                        "data_access",
                        "export",
                        "success",
                        "info",
                        "audit_events",
                        null,
                        new
                        {
                            filters = AuditQueryParser.Filters(query!),
                            exported = rows.Count,
                        },
                        bestEffort: true);
                    return Results.File(
                        Encoding.UTF8.GetBytes(builder.ToString()),
                        "application/x-ndjson",
                        $"audit-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssZ}.ndjson");
                }
                catch (AuditRequestException exception)
                {
                    return Failure(exception);
                }
                catch (AuditUnavailableException)
                {
                    return AuditEndpointSupport.Unavailable();
                }
            })
            .WithMetadata(new RequiredScope("audit-export"));

        app.MapGet(
            "/api/audit/integrity",
            (HttpContext context) =>
            {
                if (!audit.Enabled)
                {
                    return Unavailable();
                }

                try
                {
                    var report = audit.Service.VerifyIntegrity();
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "audit.integrity.verified",
                        "system",
                        "verify",
                        "success",
                        "info",
                        "audit_events",
                        null,
                        new
                        {
                            valid = report.Valid,
                            eventsChecked = report.EventsChecked,
                        },
                        bestEffort: true);
                    return Results.Ok(report);
                }
                catch (AuditUnavailableException)
                {
                    return AuditEndpointSupport.Unavailable();
                }
            })
            .WithMetadata(new RequiredScope("audit-read"));

        app.MapPost(
            "/api/audit/retention/purge",
            (HttpContext context, AuditRetentionRequest request) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var identity = context.Items["storivara.identity"] as AuthIdentity;
                    var actor = identity?.Actor ?? "local";
                    var result = audit.Service.PurgeBefore(request.Before, actor);
                    return Results.Ok(result);
                }
                catch (AuditRequestException exception)
                {
                    return Failure(exception);
                }
                catch (AuditUnavailableException)
                {
                    return AuditEndpointSupport.Unavailable();
                }
            })
            .WithMetadata(new RequiredScope("audit-admin"));
    }

    private static bool TryBuildQuery(
        string? eventType,
        string? category,
        string? actorId,
        string? actorName,
        string? targetType,
        string? targetId,
        string? outcome,
        string? from,
        string? to,
        long? after,
        int limit,
        int maxLimit,
        out AuditQuery? query,
        out string? error) =>
        AuditQueryParser.TryBuild(
            eventType,
            category,
            actorId,
            actorName,
            targetType,
            targetId,
            outcome,
            from,
            to,
            after,
            limit,
            maxLimit,
            out query,
            out error);

    private static IResult Failure(AuditRequestException exception) =>
        Results.Json(
            new WorkflowErrorResponseDto(exception.Message, []),
            statusCode: exception.StatusCode);

    private static IResult Unavailable() =>
        Results.Json(
            new WorkflowErrorResponseDto("Audit is not available.", []),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
