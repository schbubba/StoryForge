using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

/// <summary>JSON endpoints for projects.</summary>
internal static class ProjectEndpoints
{
    public static void Map(
        WebApplication app,
        ProjectApi projects,
        AuditTrail? audit = null,
        RbacService? rbac = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(projects);

        app.MapGet(
            "/api/projects",
            (bool? includeArchived, int? limit, int? offset, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var accessible = rbac is not null && principal is not null
                    ? rbac.AccessibleProjectIds(principal, RbacPermissions.ProjectRead)
                    : null;
                return Results.Ok(projects.List(
                    includeArchived ?? false,
                    limit ?? 50,
                    offset ?? 0,
                    accessible is null ? ProjectAccess.UserId(context) : null,
                    accessible));
            });

        app.MapPost(
            "/api/projects",
            (ProjectCreateRequestDto request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var organizationId = StoryForge.Core.Organizations.OrganizationIds.LocalOrganization;
                if (rbac is not null)
                {
                    if (RbacEndpointSupport.ResolveOrganizationForCreate(
                            context,
                            rbac,
                            request.OrganizationId,
                            out organizationId) is { } problem)
                    {
                        return problem;
                    }
                }

                try
                {
                    var identity = RbacEndpointSupport.Identity(context);
                    var created = projects.Create(
                        request,
                        rbac is null ? ProjectAccess.UserId(context) : RbacEndpointSupport.OwnerIdOf(identity),
                        organizationId);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "project.created",
                        "projects",
                        "create",
                        "success",
                        "info",
                        "project",
                        created.ProjectId,
                        new { name = created.Name, organizationId },
                        rollback: () => projects.DeleteCreated(created.ProjectId));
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
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var previous = projects.Snapshot(projectId);
                    var result = projects.UpdateIfMatch(
                        projectId,
                        request,
                        context.Request.Headers.IfMatch);
                    if (result.Outcome == ProjectWriteOutcome.Success)
                    {
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "project.updated",
                            "projects",
                            "update",
                            "success",
                            "info",
                            "project",
                            projectId,
                            new
                            {
                                hasName = request.Name is not null,
                                hasDescription = request.Description is not null,
                                hasSettings = request.Settings is not null,
                            },
                            rollback: () =>
                            {
                                if (previous is not null)
                                {
                                    projects.RestoreSnapshot(previous);
                                }
                            });
                    }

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
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var previous = projects.Snapshot(projectId);
                    var result = projects.ArchiveIfMatch(
                        projectId,
                        context.Request.Headers.IfMatch);
                    if (result.Outcome == ProjectWriteOutcome.Success)
                    {
                        RecordTransition(
                            context,
                            audit,
                            "project.archived",
                            "archive",
                            projectId,
                            () =>
                            {
                                if (previous is not null)
                                {
                                    projects.RestoreSnapshot(previous);
                                }
                            });
                    }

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
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var previous = projects.Snapshot(projectId);
                    var result = projects.RestoreIfMatch(
                        projectId,
                        context.Request.Headers.IfMatch);
                    if (result.Outcome == ProjectWriteOutcome.Success)
                    {
                        RecordTransition(
                            context,
                            audit,
                            "project.restored",
                            "restore",
                            projectId,
                            () =>
                            {
                                if (previous is not null)
                                {
                                    projects.RestoreSnapshot(previous);
                                }
                            });
                    }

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

    private static void RecordTransition(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        string action,
        string projectId,
        Action rollback) =>
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            "projects",
            action,
            "success",
            "info",
            "project",
            projectId,
            rollback: rollback);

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
