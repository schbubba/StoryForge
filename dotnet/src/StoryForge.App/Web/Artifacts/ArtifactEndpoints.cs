using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Artifacts;

/// <summary>JSON, content and diff endpoints for project artifacts.</summary>
internal static class ArtifactEndpoints
{
    public static void Map(
        WebApplication app,
        ArtifactApi artifacts,
        ArtifactReviewApi reviews)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(reviews);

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

        app.MapPost(
            "/api/artifacts/{artifactId}/versions/{version:int}/decision",
            (string artifactId, int version, string? projectId, ArtifactDecisionRequestDto request) =>
            {
                try
                {
                    return reviews.Decide(artifactId, version, projectId, request) is { } decision
                        ? Results.Ok(decision)
                        : NotFound($"Artifact '{artifactId}@{version}' was not found.");
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (KeyNotFoundException exception)
                {
                    return NotFound(exception.Message);
                }
                catch (ArtifactReviewConflictException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("approve"));

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}/ratings",
            (string artifactId, int version, string? projectId) =>
            {
                try
                {
                    return reviews.Ratings(artifactId, version, projectId) is { } ratings
                        ? Results.Ok(ratings)
                        : NotFound($"Artifact '{artifactId}@{version}' was not found.");
                }
                catch (KeyNotFoundException exception)
                {
                    return NotFound(exception.Message);
                }
                catch (ArtifactReviewConflictException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            });

        app.MapPost(
            "/api/artifacts/{artifactId}/versions/{version:int}/ratings",
            (string artifactId, int version, string? projectId, ArtifactRatingRequestDto request) =>
            {
                try
                {
                    return reviews.Rate(artifactId, version, projectId, request) is { } rating
                        ? Results.Created(
                            $"/api/artifacts/{artifactId}/versions/{version}/ratings",
                            rating)
                        : NotFound($"Artifact '{artifactId}@{version}' was not found.");
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (KeyNotFoundException exception)
                {
                    return NotFound(exception.Message);
                }
                catch (ArtifactReviewConflictException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));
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
