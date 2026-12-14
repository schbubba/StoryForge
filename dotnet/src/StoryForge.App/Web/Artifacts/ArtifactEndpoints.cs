using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Artifacts;

/// <summary>JSON, content and diff endpoints for project artifacts.</summary>
internal static class ArtifactEndpoints
{
    public static void Map(WebApplication app, ArtifactApi artifacts)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(artifacts);

        app.MapGet(
            "/api/projects/{projectId}/artifacts",
            (string projectId, int? limit, int? offset) =>
            {
                var families = artifacts.List(projectId, limit ?? 200, offset ?? 0);
                return families is null
                    ? NotFound($"Project '{projectId}' was not found.")
                    : Results.Ok(families);
            });

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}",
            (string artifactId, int version, string? projectId) =>
            {
                if (MissingProject(projectId) is { } problem)
                {
                    return problem;
                }

                var detail = artifacts.Get(projectId!, artifactId, version);
                return detail is null
                    ? NotFound($"Artifact '{artifactId}@{version}' was not found.")
                    : Results.Ok(detail);
            });

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}/content",
            (string artifactId, int version, string? projectId) =>
            {
                if (MissingProject(projectId) is { } problem)
                {
                    return problem;
                }

                var content = artifacts.Content(projectId!, artifactId, version);
                return content is null
                    ? NotFound($"Artifact '{artifactId}@{version}' was not found.")
                    : Results.File(
                        content.Bytes,
                        content.MediaType,
                        content.FileName,
                        enableRangeProcessing: true);
            });

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}/diff",
            (string artifactId, int version, string? projectId) =>
            {
                if (MissingProject(projectId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var diff = artifacts.Diff(projectId!, artifactId, version);
                    return diff is null
                        ? NotFound($"Artifact '{artifactId}@{version}' was not found.")
                        : Results.Ok(diff);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            });
    }

    private static IResult? MissingProject(string? projectId) =>
        string.IsNullOrWhiteSpace(projectId)
            ? Results.BadRequest(new WorkflowErrorResponseDto(
                "A projectId query value is required.",
                []))
            : null;

    private static IResult NotFound(string message) =>
        Results.NotFound(new WorkflowErrorResponseDto(message, []));
}
