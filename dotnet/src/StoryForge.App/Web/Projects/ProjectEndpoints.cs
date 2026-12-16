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
            (bool? includeArchived, int? limit, int? offset, HttpContext context) =>
                Results.Ok(projects.List(
                    includeArchived ?? false,
                    limit ?? 50,
                    offset ?? 0,
                    ProjectAccess.UserId(context))));

        app.MapPost(
            "/api/projects",
            (ProjectCreateRequestDto request, HttpContext context) =>
            {
                try
                {
                    var created = projects.Create(
                        request,
                        ProjectAccess.UserId(context));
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

                context.Response.Headers.ETag = ProjectEtags.For(project.ProjectId, project.UpdatedAt);
                return Results.Ok(project);
            });

        app.MapPatch(
            "/api/projects/{projectId}",
            (string projectId, ProjectUpdateRequestDto request, HttpContext context) =>
            {
                try
                {
                    var result = projects.UpdateIfMatch(
                        projectId,
                        request,
                        context.Request.Headers.IfMatch);
                    return WriteResult(projectId, result, context);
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
                try
                {
                    var result = projects.ArchiveIfMatch(
                        projectId,
                        context.Request.Headers.IfMatch);
                    return WriteResult(projectId, result, context);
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
                try
                {
                    var result = projects.RestoreIfMatch(
                        projectId,
                        context.Request.Headers.IfMatch);
                    return WriteResult(projectId, result, context);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("admin"));

    }

    private static IResult WriteResult(
        string projectId,
        ProjectWriteResult result,
        HttpContext context) =>
        result.Outcome switch
        {
            ProjectWriteOutcome.Success => Written(result.Project!, context),
            ProjectWriteOutcome.NotFound => NotFound(projectId),
            _ => PreconditionFailed(),
        };

    private static IResult Written(ProjectDetailDto project, HttpContext context)
    {
        context.Response.Headers.ETag = ProjectEtags.For(project.ProjectId, project.UpdatedAt);
        return Results.Ok(project);
    }

    private static IResult NotFound(string projectId) =>
        Results.NotFound(new WorkflowErrorResponseDto(
            $"Project '{projectId}' was not found.",
            []));

    private static IResult PreconditionFailed() =>
        Results.Json(
            new WorkflowErrorResponseDto(
                "The project changed since you read it. Reload and try again.",
                []),
            statusCode: StatusCodes.Status412PreconditionFailed);
}
