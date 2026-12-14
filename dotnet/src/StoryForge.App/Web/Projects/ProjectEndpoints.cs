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
            (string projectId) =>
                projects.Get(projectId) is { } project
                    ? Results.Ok(project)
                    : NotFound(projectId));

        app.MapPatch(
            "/api/projects/{projectId}",
            (string projectId, ProjectUpdateRequestDto request) =>
            {
                try
                {
                    return projects.Update(projectId, request) is { } project
                        ? Results.Ok(project)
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

        app.MapPost(
            "/api/projects/{projectId}/archive",
            (string projectId) =>
            {
                try
                {
                    return projects.Archive(projectId) is { } project
                        ? Results.Ok(project)
                        : NotFound(projectId);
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
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
            "/api/projects/{projectId}/approvals",
            (string projectId) =>
                projects.Approvals(projectId) is { } approvals
                    ? Results.Ok(approvals)
                    : NotFound(projectId));

        app.MapPost(
            "/api/projects/{projectId}/restore",
            (string projectId) =>
            {
                try
                {
                    return projects.Restore(projectId) is { } project
                        ? Results.Ok(project)
                        : NotFound(projectId);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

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
}
