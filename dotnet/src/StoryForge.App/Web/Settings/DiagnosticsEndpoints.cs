using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Diagnostics bundles and read-only occurrence history. Bundle files hold
/// logs, so those routes are admin; occurrence reads need read scope.
/// </summary>
internal static class DiagnosticsEndpoints
{
    public static void Map(
        WebApplication app,
        DiagnosticsBundleService service,
        DiagnosticsOccurrenceReader occurrences,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(occurrences);

        app.MapPost(
                "/api/settings/diagnostics",
                async (HttpContext context, CancellationToken cancellationToken) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var bundle = await service.CreateAsync(cancellationToken);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "diagnostics.bundle.created",
                        "administration",
                        "create_diagnostics_bundle",
                        "success",
                        "info",
                        "diagnostics_bundle",
                        bundle.BundleId,
                        new
                        {
                            bundleId = bundle.BundleId,
                            sizeBytes = bundle.SizeBytes,
                        });
                    return Results.Ok(bundle);
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
                "/api/settings/diagnostics/{bundleId}",
                (string bundleId, HttpContext context) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var path = service.FindBundle(bundleId);
                    if (path is null)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            "The diagnostics bundle was not found or has expired.",
                            []));
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "diagnostics.bundle.read",
                        "administration",
                        "read_diagnostics_bundle",
                        "success",
                        "info",
                        "diagnostics_bundle",
                        bundleId,
                        new { bundleId });
                    return Results.File(path, "application/json", bundleId + ".json");
                })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
                "/api/diagnostics/occurrences",
                async (HttpRequest request, CancellationToken cancellationToken) =>
                {
                    DiagnosticOccurrenceQuery query;
                    try
                    {
                        query = ParseQuery(request.Query, DateTimeOffset.UtcNow);
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            exception.Message,
                            [],
                            "diagnostics.invalid-query"));
                    }

                    return Results.Ok(
                        await occurrences
                            .QueryAsync(query, cancellationToken)
                            .ConfigureAwait(false));
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapGet(
                "/api/diagnostics/occurrences/{occurrenceId}",
                async (string occurrenceId, CancellationToken cancellationToken) =>
                {
                    var occurrence = await occurrences
                        .GetAsync(occurrenceId, cancellationToken)
                        .ConfigureAwait(false);
                    return occurrence is null
                        ? Results.NotFound(new WorkflowErrorResponseDto(
                            "The diagnostic occurrence was not found.",
                            [],
                            "diagnostics.occurrence-not-found"))
                        : Results.Ok(occurrence);
                })
            .WithMetadata(new RequiredScope("read"));

        app.MapGet(
                "/api/diagnostics/fingerprints",
                async (HttpRequest request, CancellationToken cancellationToken) =>
                {
                    DiagnosticOccurrenceQuery query;
                    try
                    {
                        query = ParseQuery(request.Query, DateTimeOffset.UtcNow);
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            exception.Message,
                            [],
                            "diagnostics.invalid-query"));
                    }

                    return Results.Ok(
                        await occurrences
                            .FingerprintsAsync(query, cancellationToken)
                            .ConfigureAwait(false));
                })
            .WithMetadata(new RequiredScope("read"));
    }

    internal static DiagnosticOccurrenceQuery ParseQuery(
        IQueryCollection values,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(values);

        DateTimeOffset? ParseOptional(string name)
        {
            var raw = Value(values, name);
            return raw is null
                ? null
                : DiagnosticsOccurrenceReader.ParseTime(raw, now, name);
        }

        int? ParseInteger(string name)
        {
            var raw = Value(values, name);
            if (raw is null)
            {
                return null;
            }

            if (!int.TryParse(
                    raw,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsed)
                || parsed < 0)
            {
                throw new ArgumentException($"{name} must be a non-negative integer.");
            }

            return parsed;
        }

        var severity = Value(values, "severity")?.ToLowerInvariant();
        if (severity is "both" or "all")
        {
            severity = null;
        }

        if (severity is not null && severity is not ("error" or "warning"))
        {
            throw new ArgumentException("severity must be error or warning.");
        }

        var workflowId = Value(values, "workflowId") ?? Value(values, "workflow");
        var workflowVersion = Value(values, "workflowVersion");
        if (workflowId is not null)
        {
            var at = workflowId.LastIndexOf('@');
            if (at > 0)
            {
                workflowVersion ??= workflowId[(at + 1)..];
                workflowId = workflowId[..at];
            }
        }

        var query = new DiagnosticOccurrenceQuery
        {
            Since = ParseOptional("since"),
            Until = ParseOptional("until"),
            Severity = severity,
            Category = Value(values, "category"),
            Boundary = Value(values, "boundary") ?? Value(values, "sourceBoundary"),
            Code = Value(values, "code"),
            Operation = Value(values, "operation"),
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            RunId = Value(values, "runId") ?? Value(values, "run"),
            StepId = Value(values, "stepId") ?? Value(values, "step"),
            Attempt = ParseInteger("attempt"),
            ProjectId = Value(values, "projectId") ?? Value(values, "project"),
            ProviderId = Value(values, "providerId") ?? Value(values, "provider"),
            IntegrationId = Value(values, "integrationId") ?? Value(values, "integration"),
            ConnectionId = Value(values, "connectionId") ?? Value(values, "connection"),
            Fingerprint = Value(values, "fingerprint"),
            TraceId = Value(values, "traceId") ?? Value(values, "trace"),
            Limit = ParseInteger("limit") ?? 50,
            Offset = ParseInteger("offset") ?? 0,
        };
        return DiagnosticsOccurrenceReader.Normalize(query, now);
    }

    private static string? Value(IQueryCollection values, string name)
    {
        var raw = values[name].ToString();
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }
}
