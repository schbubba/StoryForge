using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

/// <summary>JSON endpoints for projects.</summary>
internal static class ProjectEndpoints
{
    public static void Map(WebApplication app, ProjectApi projects)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(projects);

        app.MapGet(
            "/api/projects",
            (bool? includeArchived, int? limit) =>
                Results.Ok(projects.List(includeArchived ?? false, limit ?? 50)));

        app.MapPost(
            "/api/projects",
            (ProjectCreateRequestDto request) =>
            {
                try
                {
                    var created = projects.Create(request);
                    return Results.Created($"/api/projects/{created.ProjectId}", created);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
            "/api/projects/{projectId}",
            (string projectId, HttpContext context) =>
            {
                if (projects.Get(projectId) is not { } project)
                {
                    return NotFound(projectId);
                }

                context.Response.Headers.ETag = ETag(project);
                return Results.Ok(project);
            });

        app.MapPatch(
            "/api/projects/{projectId}",
            (string projectId, ProjectUpdateRequestDto request, HttpContext context) =>
            {
                if (projects.Get(projectId) is not { } current)
                {
                    return NotFound(projectId);
                }

                if (!MatchesIfMatch(context.Request.Headers.IfMatch, ETag(current)))
                {
                    return PreconditionFailed();
                }

                try
                {
                    if (projects.Update(projectId, request) is not { } project)
                    {
                        return NotFound(projectId);
                    }

                    context.Response.Headers.ETag = ETag(project);
                    return Results.Ok(project);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/archive",
            (string projectId, HttpContext context) =>
            {
                if (projects.Get(projectId) is not { } current)
                {
                    return NotFound(projectId);
                }

                if (!MatchesIfMatch(context.Request.Headers.IfMatch, ETag(current)))
                {
                    return PreconditionFailed();
                }

                try
                {
                    if (projects.Archive(projectId) is not { } project)
                    {
                        return NotFound(projectId);
                    }

                    context.Response.Headers.ETag = ETag(project);
                    return Results.Ok(project);
                }
                catch (ProjectArchiveBlockedException exception)
                {
                    return Results.Conflict(new ProjectArchiveBlockedDto(
                        exception.Message,
                        exception.RunIds));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
            "/api/projects/{projectId}/approvals",
            (string projectId) =>
                projects.Approvals(projectId) is { } approvals
                    ? Results.Ok(approvals)
                    : NotFound(projectId));

        app.MapPost(
            "/api/projects/{projectId}/restore",
            (string projectId, HttpContext context) =>
            {
                if (projects.Get(projectId) is not { } current)
                {
                    return NotFound(projectId);
                }

                if (!MatchesIfMatch(context.Request.Headers.IfMatch, ETag(current)))
                {
                    return PreconditionFailed();
                }

                try
                {
                    if (projects.Restore(projectId) is not { } project)
                    {
                        return NotFound(projectId);
                    }

                    context.Response.Headers.ETag = ETag(project);
                    return Results.Ok(project);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
            "/api/projects/{projectId}/locations",
            (string projectId) =>
                projects.Locations(projectId) is { } locations
                    ? Results.Ok(locations)
                    : NotFound(projectId));

        app.MapPost(
            "/api/projects/{projectId}/locations",
            (string projectId, ProjectLocationCreateRequestDto request) =>
            {
                try
                {
                    return projects.CreateLocation(projectId, request) is { } location
                        ? Results.Created(
                            $"/api/projects/{projectId}/locations",
                            location)
                        : NotFound(projectId);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPatch(
            "/api/projects/{projectId}/locations/{locationId}",
            (string projectId, string locationId, ProjectLocationUpdateRequestDto request) =>
            {
                try
                {
                    return projects.UpdateLocation(projectId, locationId, request) is { } location
                        ? Results.Ok(location)
                        : NotFound(projectId);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapDelete(
            "/api/projects/{projectId}/locations/{locationId}",
            (string projectId, string locationId) =>
                projects.DeleteLocation(projectId, locationId)
                    ? Results.NoContent()
                    : NotFound(projectId))
            .WithMetadata(new RequiredScope("run"));
    }

    private static IResult NotFound(string projectId) =>
        Results.NotFound(new WorkflowErrorResponseDto(
            $"Project '{projectId}' was not found.",
            []));

    /// <summary>A strong validator for one project state.</summary>
    private static string ETag(ProjectDetailDto project) =>
        $"\"{project.ProjectId}-{project.UpdatedAt.ToUniversalTime().Ticks:x}\"";

    /// <summary>
    /// A missing If-Match is no precondition, so an older client keeps working.
    /// A present value must name the current state.
    /// </summary>
    private static bool MatchesIfMatch(string? header, string etag)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Trim() == "*")
        {
            return true;
        }

        return header
            .Split(',')
            .Any(value => string.Equals(value.Trim(), etag, StringComparison.Ordinal));
    }

    private static IResult PreconditionFailed() =>
        Results.Json(
            new WorkflowErrorResponseDto(
                "The project changed since you read it. Reload and try again.",
                []),
            statusCode: StatusCodes.Status412PreconditionFailed);
}
