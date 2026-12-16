using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Checks project ownership beside the credential scope. Unknown projects and
/// projects owned by another user both return 404.
/// </summary>
internal static class ProjectAccess
{
    public static string? UserId(HttpContext context) =>
        (context.Items["storivara.identity"] as AuthIdentity)?.UserId;

    public static bool Owns(ProjectRecord project, string? userId) =>
        userId is null
        || string.Equals(
            project.OwnerUserId ?? UserIds.LocalOwner,
            userId,
            StringComparison.Ordinal);

    /// <summary>Returns the project only when it exists and this user owns it.</summary>
    public static ProjectRecord? FindOwned(
        IProjectStore projects,
        string? projectId,
        string? userId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return null;
        }

        var project = projects.Get(projectId);
        return project is not null && Owns(project, userId) ? project : null;
    }

    public static void UseOwnership(
        WebApplication app,
        IProjectStore projects,
        WorkflowRunStore runs)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(runs);

        app.Use(async (context, next) =>
        {
            var userId = UserId(context);
            if (userId is null
                || !context.Request.Path.StartsWithSegments(
                    "/api",
                    StringComparison.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var projectId = RouteValue(context, "projectId");
            if (string.IsNullOrWhiteSpace(projectId))
            {
                projectId = context.Request.Query["projectId"].FirstOrDefault();
            }

            if (!string.IsNullOrWhiteSpace(projectId)
                && projects.Get(projectId) is { } project
                && !Owns(project, userId))
            {
                await NotFound(
                        context,
                        $"Project '{projectId}' was not found.")
                    .ConfigureAwait(false);
                return;
            }

            var runId = RouteValue(context, "runId");
            if (!string.IsNullOrWhiteSpace(runId)
                && runs.GetRun(runId) is { } run
                && !string.IsNullOrWhiteSpace(run.ProjectId)
                && projects.Get(run.ProjectId) is { } runProject
                && !Owns(runProject, userId))
            {
                await NotFound(context, $"Run '{runId}' was not found.")
                    .ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });
    }

    private static string? RouteValue(HttpContext context, string name) =>
        context.Request.RouteValues.TryGetValue(name, out var value)
            ? value?.ToString()
            : null;

    private static Task NotFound(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return context.Response.WriteAsJsonAsync(
            new WorkflowErrorResponseDto(message, []));
    }
}
