using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Exports;

/// <summary>Project export routes. No route returns an absolute path.</summary>
internal static class ExportEndpoints
{
    public static void Map(
        WebApplication app,
        ExportService exports,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(exports);

        app.MapPost(
                "/api/projects/{projectId}/exports",
                (string projectId, HttpContext context) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var export = exports.Create(projectId);
                        if (export is null)
                        {
                            return NotFound(projectId);
                        }

                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "project.export.created",
                            "data_access",
                            "create_export",
                            "success",
                            "info",
                            "project_export",
                            export.ExportId,
                            new
                            {
                                projectId = export.ProjectId,
                                exportId = export.ExportId,
                                mediaType = export.MediaType,
                                sizeBytes = export.SizeBytes,
                            });
                        return Results.Created(export.DownloadUrl, export);
                    }
                    catch (ExportBlockedException exception)
                    {
                        return Results.Conflict(new ExportBlockedDto(
                            exception.Message,
                            exception.Blockers));
                    }
                })
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
                "/api/exports/{exportId}",
                (string exportId, HttpContext context) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var identity = RbacEndpointSupport.Identity(context);
                    var owner = identity is null
                        ? ProjectAccess.UserId(context)
                        : RbacEndpointSupport.OwnerIdOf(identity);
                    var file = exports.Get(
                        exportId,
                        owner,
                        allowAuthorizedProject: identity is not null);
                    if (file is null)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            $"Export '{exportId}' was not found.",
                            []));
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "project.export.downloaded",
                        "data_access",
                        "download_export",
                        "success",
                        "info",
                        "project_export",
                        exportId,
                        new
                        {
                            exportId,
                            mediaType = file.MediaType,
                            byteLength = file.Bytes.Length,
                        });
                    return Results.File(file.Bytes, file.MediaType, file.FileName);
                })
            .WithMetadata(new RequiredScope("read"));
    }

    private static IResult NotFound(string projectId) =>
        Results.NotFound(new WorkflowErrorResponseDto(
            $"Project '{projectId}' was not found.",
            []));
}
