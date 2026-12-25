using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Organization and project report generation status, request, refresh,
/// regenerate, cancel and download endpoints.
/// </summary>
internal static class ReportingGenerationEndpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";

    public static void Map(
        WebApplication app,
        ReportingGenerationService service,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);
        MapOrganization(app, service, audit);
        MapProject(app, service, audit);
        MapPreviews(app, service);
    }

    private static void MapOrganization(
        WebApplication app,
        ReportingGenerationService service,
        AuditTrail? audit)
    {
        const string Base = "/api/organizations/{organizationId}/reporting/generations";

        app.MapGet(
            Base,
            (string organizationId, int? limit, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.ListGenerations(
                        principal,
                        organizationId,
                        projectId: null,
                        limit));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/{{generationId}}",
            (string organizationId, string generationId, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var job = service.GetGeneration(
                        principal,
                        organizationId,
                        projectId: null,
                        generationId);
                    RecordDocumentReadIfPresent(context, audit, service, job);
                    return Results.Ok(job);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/{{generationId}}/download",
            (string organizationId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var download = service.GetOrganizationDownload(
                        principal,
                        organizationId,
                        generationId);
                    RecordDownloaded(context, audit, download);
                    return Results.File(
                        download.Bytes,
                        download.MediaType,
                        download.FileName,
                        enableRangeProcessing: true);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            Base,
            async (string organizationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportGenerationRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RequestGeneration(
                        principal,
                        organizationId,
                        projectId: null,
                        body,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/{{generationId}}/refresh",
            async (string organizationId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadOptionalJsonAsync<
                    ReportGenerationRefreshRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RefreshGeneration(
                        principal,
                        organizationId,
                        projectId: null,
                        generationId,
                        body,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/{{generationId}}/regenerate",
            (string organizationId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RegenerateGeneration(
                        principal,
                        organizationId,
                        projectId: null,
                        generationId,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/{{generationId}}/cancel",
            (string organizationId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var outcome = service.CancelGeneration(
                        principal,
                        organizationId,
                        projectId: null,
                        generationId);
                    if (outcome.Changed)
                    {
                        RecordCancelled(context, audit, outcome.Job);
                    }

                    return Results.Ok(outcome.Job);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static void MapProject(
        WebApplication app,
        ReportingGenerationService service,
        AuditTrail? audit)
    {
        const string Base = "/api/projects/{projectId}/reporting";

        app.MapGet(
            $"{Base}/definitions",
            (string projectId) =>
            {
                try
                {
                    return Results.Ok(service.ListProjectDefinitions(projectId));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/generations",
            (string projectId, int? limit, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.ListGenerations(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        limit));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/generations/{{generationId}}",
            (string projectId, string generationId, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var job = service.GetGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId);
                    RecordDocumentReadIfPresent(context, audit, service, job);
                    return Results.Ok(job);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/generations/{{generationId}}/download",
            (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var download = service.GetDownload(principal, projectId, generationId);
                    RecordDownloaded(context, audit, download);
                    return Results.File(
                        download.Bytes,
                        download.MediaType,
                        download.FileName,
                        enableRangeProcessing: true);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations",
            async (string projectId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportGenerationRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RequestGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        body,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations/{{generationId}}/refresh",
            async (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadOptionalJsonAsync<
                    ReportGenerationRefreshRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RefreshGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId,
                        body,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations/{{generationId}}/regenerate",
            (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RegenerateGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations/{{generationId}}/cancel",
            (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var outcome = service.CancelGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId);
                    if (outcome.Changed)
                    {
                        RecordCancelled(context, audit, outcome.Job);
                    }

                    return Results.Ok(outcome.Job);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static void MapPreviews(
        WebApplication app,
        ReportingGenerationService service)
    {
        app.MapPost(
            "/api/organizations/{organizationId}/reporting/preview",
            async (string organizationId, HttpContext context) =>
            {
                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportPreviewRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.Preview(
                        principal,
                        organizationId,
                        projectId: null,
                        body));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/projects/{projectId}/reporting/preview",
            async (string projectId, HttpContext context) =>
            {
                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportPreviewRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.Preview(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        body));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static IResult AcceptedOrOk(
        HttpContext context,
        ReportGenerationCreateOutcome outcome)
    {
        var job = outcome.Job;
        if (outcome.Created)
        {
            context.Response.Headers.Location = job.ProjectId is null
                ? $"/api/organizations/{Uri.EscapeDataString(job.OrganizationId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}"
                : $"/api/projects/{Uri.EscapeDataString(job.ProjectId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}";
        }

        return Results.Json(
            job,
            statusCode: outcome.Created
                ? StatusCodes.Status202Accepted
                : StatusCodes.Status200OK);
    }

    private static string? ActorName(HttpContext context) =>
        (context.Items["storivara.identity"] as AuthIdentity)?.DisplayName;

    private static void RecordRequested(
        HttpContext context,
        AuditTrail? audit,
        ReportGenerationDto job)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["format"] = job.Format,
            ["scopeKind"] = ScopeKind(job),
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        Record(
            context,
            audit,
            ReportingAuditEvents.GenerationRequested,
            job,
            "request",
            ReportingAuditContract.SuccessOutcome,
            metadata);
    }

    private static void RecordCancelled(
        HttpContext context,
        AuditTrail? audit,
        ReportGenerationDto job)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["scopeKind"] = ScopeKind(job),
            ["outcome"] = job.State == ReportingGenerationJobStates.Cancelled
                ? "cancelled"
                : "requested",
            ["format"] = job.Format,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["reasonCode"] = "user_requested",
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        Record(
            context,
            audit,
            ReportingAuditEvents.GenerationCancelled,
            job,
            "cancel",
            ReportingAuditContract.SuccessOutcome,
            metadata);
    }

    private static void RecordDocumentReadIfPresent(
        HttpContext context,
        AuditTrail? audit,
        ReportingGenerationService service,
        ReportGenerationDto job)
    {
        if (audit is null
            || !string.Equals(job.State, ReportingGenerationJobStates.Completed, StringComparison.Ordinal)
            || job.OutputArtifactId is null
            || job.OutputArtifactVersion is null)
        {
            return;
        }

        var bytes = service.OutputByteCount(job);
        if (bytes is null)
        {
            return;
        }

        Record(
            context,
            audit,
            ReportingAuditEvents.DocumentRead,
            job,
            "read",
            ReportingAuditContract.SuccessOutcome,
            DocumentMetadata(job, bytes.Value));
    }

    private static void RecordDownloaded(
        HttpContext context,
        AuditTrail? audit,
        ReportGenerationDownload download)
    {
        Record(
            context,
            audit,
            ReportingAuditEvents.DocumentDownloaded,
            download.Job,
            "download",
            ReportingAuditContract.SuccessOutcome,
            DocumentMetadata(download.Job, download.Bytes.LongLength));
    }

    private static Dictionary<string, object?> DocumentMetadata(
        ReportGenerationDto job,
        long byteCount)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["artifactId"] = job.OutputArtifactId!,
            ["artifactVersion"] = job.OutputArtifactVersion!.Value,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["scopeKind"] = ScopeKind(job),
            ["byteCount"] = byteCount,
            ["format"] = job.Format,
            ["templateVersion"] = job.TemplateVersion,
            ["generationId"] = job.GenerationId,
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        return metadata;
    }

    private static void Record(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        ReportGenerationDto job,
        string action,
        string outcome,
        IReadOnlyDictionary<string, object?> metadata)
    {
        if (audit is null)
        {
            return;
        }

        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            eventType,
            job.OrganizationId,
            action,
            "report_generation",
            job.GenerationId,
            metadata));
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            ReportingAuditEvents.Category,
            action,
            outcome,
            "info",
            "report_generation",
            job.GenerationId,
            normalized);
    }

    private static string ScopeKind(ReportGenerationDto job) =>
        job.ProjectId is null
            ? ReportScopeKinds.Organization
            : ReportScopeKinds.Project;
}
