using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Exports;

/// <summary>Project export routes. No route returns an absolute path.</summary>
internal static class ExportEndpoints
{
    public static void Map(WebApplication app, ExportService exports)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(exports);

        app.MapPost(
                "/api/projects/{projectId}/exports",
                (string projectId) =>
                {
                    try
                    {
                        return exports.Create(projectId) is { } export
                            ? Results.Created(export.DownloadUrl, export)
                            : NotFound(projectId);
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
                    var identity = RbacEndpointSupport.Identity(context);
                    var owner = identity is null
                        ? ProjectAccess.UserId(context)
                        : RbacEndpointSupport.OwnerIdOf(identity);
                    return exports.Get(
                            exportId,
                            owner,
                            allowAuthorizedProject: identity is not null) is { } file
                        ? Results.File(file.Bytes, file.MediaType, file.FileName)
                        : Results.NotFound(new WorkflowErrorResponseDto(
                            $"Export '{exportId}' was not found.",
                            []));
                })
            .WithMetadata(new RequiredScope("read"));
    }

    private static IResult NotFound(string projectId) =>
        Results.NotFound(new WorkflowErrorResponseDto(
            $"Project '{projectId}' was not found.",
            []));
}
