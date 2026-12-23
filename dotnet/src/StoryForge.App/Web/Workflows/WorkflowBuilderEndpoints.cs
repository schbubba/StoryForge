using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Projects;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>JSON endpoints for draft authoring, validation, testing, publishing and import/export.</summary>
internal static class WorkflowBuilderEndpoints
{
    public static void Map(
        WebApplication app,
        WorkflowBuilderService builder,
        IProjectStore projects,
        RbacService? rbac = null,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(projects);

        app.MapGet(
            "/api/workflow-builder/templates",
            () => Results.Ok(builder.Templates()));

        app.MapGet(
            "/api/workflow-builder/drafts",
            (HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                return Results.Ok(builder.ListDrafts(organizationId));
            });

        app.MapPost(
            "/api/workflow-builder/drafts",
            (WorkflowBuilderCreateRequestDto? request, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var draft = builder.CreateDraft(organizationId, request);
                    context.Response.Headers.ETag = WorkflowDraftEtags.For(
                        draft.DraftId,
                        draft.UpdatedAt);
                    return Results.Created(
                        $"/api/workflow-builder/drafts/{draft.DraftId}",
                        draft);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or KeyNotFoundException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
            "/api/workflow-builder/drafts/{draftId}",
            (string draftId, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var draft = builder.GetDraft(organizationId, draftId);
                    if (draft is null)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            $"Workflow draft '{draftId}' was not found.",
                            []));
                    }

                    context.Response.Headers.ETag = WorkflowDraftEtags.For(
                        draft.DraftId,
                        draft.UpdatedAt);
                    return Results.Ok(draft);
                }
                catch (ArgumentException exception)
                {
                    return Failure(exception);
                }
            });

        app.MapPut(
            "/api/workflow-builder/drafts/{draftId}",
            (string draftId, WorkflowBuilderDraftContentDto content, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var updated = builder.UpdateDraft(
                        organizationId,
                        draftId,
                        content,
                        context.Request.Headers.IfMatch);
                    context.Response.Headers.ETag = WorkflowDraftEtags.For(
                        updated.DraftId,
                        updated.UpdatedAt);
                    return Results.Ok(updated);
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or WorkflowBuilderPreconditionException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapDelete(
            "/api/workflow-builder/drafts/{draftId}",
            (string draftId, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    return builder.DeleteDraft(organizationId, draftId)
                        ? Results.NoContent()
                        : Results.NotFound(new WorkflowErrorResponseDto(
                            $"Workflow draft '{draftId}' was not found.",
                            []));
                }
                catch (ArgumentException exception)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPost(
            "/api/workflow-builder/drafts/{draftId}/validate",
            (string draftId, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    return Results.Ok(builder.ValidateDraft(organizationId, draftId));
                }
                catch (Exception exception) when (
                    exception is ArgumentException or KeyNotFoundException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("read"));

        app.MapGet(
            "/api/workflow-builder/drafts/{draftId}/export",
            (string draftId, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    return Results.Ok(builder.ExportDraft(organizationId, draftId));
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or IOException
                        or UnauthorizedAccessException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/workflow-builder/drafts/{draftId}/publish",
            (string draftId, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var published = builder.PublishDraft(organizationId, draftId);
                    return Results.Created(
                        $"/api/workflows/{published.Id}/{published.Version}",
                        published);
                }
                catch (WorkflowBuilderValidationException exception)
                {
                    return ValidationFailure(exception);
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or WorkflowBuilderConflictException
                        or IOException
                        or UnauthorizedAccessException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapPost(
            "/api/workflow-builder/import",
            (WorkflowBuilderImportRequestDto request, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var draft = builder.ImportDraft(organizationId, request);
                    context.Response.Headers.ETag = WorkflowDraftEtags.For(
                        draft.DraftId,
                        draft.UpdatedAt);
                    return Results.Created(
                        $"/api/workflow-builder/drafts/{draft.DraftId}",
                        draft);
                }
                catch (WorkflowBuilderValidationException exception)
                {
                    return ValidationFailure(exception);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or IOException
                        or UnauthorizedAccessException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
            "/api/workflow-builder/versions/{id}",
            (string id, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    return Results.Ok(builder.ListVersions(organizationId, id));
                }
                catch (ArgumentException exception)
                {
                    return Failure(exception);
                }
            });

        app.MapPost(
            "/api/workflow-builder/drafts/{draftId}/test",
            async (
                string draftId,
                WorkflowBuilderTestRunRequestDto request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (string.IsNullOrWhiteSpace(request.ProjectId))
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        "A projectId is required to start a draft test run.",
                        []));
                }

                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                ProjectRecord? project;
                if (rbac is not null)
                {
                    if (RbacEndpointSupport.RequireProject(
                            context,
                            rbac,
                            request.ProjectId,
                            RbacPermissions.WorkflowExecute) is { } projectProblem)
                    {
                        return projectProblem;
                    }

                    project = rbac.GetProject(request.ProjectId.Trim());
                }
                else
                {
                    project = projects.Get(request.ProjectId.Trim());
                    if (project is not null
                        && !ProjectAccess.Owns(project, ProjectAccess.UserId(context)))
                    {
                        project = null;
                    }
                }

                if (project is null)
                {
                    return Results.NotFound(new WorkflowErrorResponseDto(
                        $"Project '{request.ProjectId}' was not found.",
                        []));
                }

                var organizationId = RbacService.EffectiveOrganizationId(project);

                try
                {
                    var identity = RbacEndpointSupport.Identity(context);
                    var attribution = RunAgentAttribution.Empty;
                    var initiatedByUserId = RbacEndpointSupport.OwnerIdOf(identity);
                    var executingServiceIdentityId =
                        RbacEndpointSupport.ExecutingServiceIdOf(identity);
                    var (response, error) = await builder
                        .TestDraftAsync(
                            organizationId,
                            draftId,
                            request,
                            cancellationToken,
                            rbac is null ? ProjectAccess.UserId(context) : null,
                            initiatedByUserId,
                            executingServiceIdentityId,
                            agentAttribution: () => attribution =
                                RbacEndpointSupport.RunAgentAttributionOf(rbac, identity))
                        .ConfigureAwait(false);
                    if (response is null)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            error ?? "The draft test run could not start.",
                            []));
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "run.started",
                        "workflows",
                        "start",
                        "success",
                        "info",
                        "run",
                        response.RunId,
                        new
                        {
                            projectId = request.ProjectId,
                            draftId,
                            initiatedByUserId,
                            executingServiceIdentityId,
                            executingAgentId = attribution.AgentId,
                            executingAgentName = attribution.AgentName,
                            executingAgentInstructionRevision = attribution.InstructionRevision,
                            executingAgentInstructionSha256 = attribution.InstructionsSha256,
                        });
                    return Results.Accepted(
                        $"/api/runs/{response.RunId}",
                        response);
                }
                catch (WorkflowBuilderValidationException exception)
                {
                    return ValidationFailure(exception);
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or InvalidOperationException
                        or IOException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));

        app.MapGet(
            "/api/workflows/{id}/{version}/export",
            (string id, string version, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    return Results.Ok(builder.ExportPublished(
                        organizationId,
                        id,
                        version));
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or IOException
                        or UnauthorizedAccessException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("run"));
    }

    private static IResult Failure(Exception exception) =>
        exception switch
        {
            KeyNotFoundException => Results.NotFound(new WorkflowErrorResponseDto(
                exception.Message,
                [])),
            WorkflowBuilderPreconditionException => Results.Json(
                new WorkflowErrorResponseDto(exception.Message, []),
                statusCode: StatusCodes.Status412PreconditionFailed),
            WorkflowBuilderConflictException => Results.Conflict(
                new WorkflowErrorResponseDto(exception.Message, [])),
            ArgumentException => Results.BadRequest(new WorkflowErrorResponseDto(
                exception.Message,
                [])),
            WorkflowBuilderValidationException validation =>
                ValidationFailure(validation),
            InvalidOperationException => Results.Conflict(
                new WorkflowErrorResponseDto(exception.Message, [])),
            IOException or UnauthorizedAccessException => Results.Json(
                new WorkflowErrorResponseDto(
                    "The workflow builder could not read or write the workflow package.",
                    []),
                statusCode: StatusCodes.Status500InternalServerError),
            _ => Results.Json(
                new WorkflowErrorResponseDto(
                    "The workflow builder could not complete the request.",
                    []),
                statusCode: StatusCodes.Status500InternalServerError),
        };

    private static IResult ValidationFailure(WorkflowBuilderValidationException exception) =>
        Results.BadRequest(new WorkflowErrorResponseDto(
            exception.Message,
            exception.Diagnostics
                .Select(diagnostic => new WorkflowDiagnosticDto(
                    diagnostic.Code,
                    diagnostic.Message,
                    diagnostic.File,
                    null))
                .ToArray()));
}
