using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Projects;

namespace StoryForge.App.Web.Workflows;

/// <summary>JSON endpoints for draft authoring, validation, testing, publishing and import/export.</summary>
internal static class WorkflowBuilderEndpoints
{
    public static void Map(
        WebApplication app,
        WorkflowBuilderService builder,
        RbacService? rbac = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(builder);

        app.MapGet(
            "/api/workflow-builder/templates",
            () => Results.Ok(builder.Templates()));

        app.MapGet(
            "/api/workflow-builder/drafts",
            () => Results.Ok(builder.ListDrafts()));

        app.MapPost(
            "/api/workflow-builder/drafts",
            (WorkflowBuilderCreateRequestDto? request) =>
            {
                try
                {
                    var draft = builder.CreateDraft(request);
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
            (string draftId) =>
            {
                try
                {
                    var draft = builder.GetDraft(draftId);
                    return draft is null
                        ? Results.NotFound(new WorkflowErrorResponseDto(
                            $"Workflow draft '{draftId}' was not found.",
                            []))
                        : Results.Ok(draft);
                }
                catch (ArgumentException exception)
                {
                    return Failure(exception);
                }
            });

        app.MapPut(
            "/api/workflow-builder/drafts/{draftId}",
            (string draftId, WorkflowBuilderDraftContentDto content) =>
            {
                try
                {
                    return Results.Ok(builder.UpdateDraft(draftId, content));
                }
                catch (Exception exception) when (
                    exception is ArgumentException or KeyNotFoundException)
                {
                    return Failure(exception);
                }
            })
            .WithMetadata(new RequiredScope("admin"));

        app.MapDelete(
            "/api/workflow-builder/drafts/{draftId}",
            (string draftId) =>
            {
                try
                {
                    return builder.DeleteDraft(draftId)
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
            (string draftId) =>
            {
                try
                {
                    return Results.Ok(builder.ValidateDraft(draftId));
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
            (string draftId) =>
            {
                try
                {
                    return Results.Ok(builder.ExportDraft(draftId));
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or IOException
                        or UnauthorizedAccessException)
                {
                    return Failure(exception);
                }
            });

        app.MapPost(
            "/api/workflow-builder/drafts/{draftId}/publish",
            (string draftId) =>
            {
                try
                {
                    var published = builder.PublishDraft(draftId);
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
            (WorkflowBuilderImportRequestDto request) =>
            {
                try
                {
                    var draft = builder.ImportDraft(request);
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
            (string id) =>
            {
                try
                {
                    return Results.Ok(builder.ListVersions(id));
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
                if (rbac is not null
                    && RbacEndpointSupport.RequireProject(
                        context,
                        rbac,
                        request.ProjectId,
                        RbacPermissions.WorkflowExecute) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var identity = RbacEndpointSupport.Identity(context);
                    var (response, error) = await builder
                        .TestDraftAsync(
                            draftId,
                            request,
                            cancellationToken,
                            rbac is null ? ProjectAccess.UserId(context) : null,
                            RbacEndpointSupport.OwnerIdOf(identity),
                            RbacEndpointSupport.ExecutingServiceIdOf(identity))
                        .ConfigureAwait(false);
                    if (response is null)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            error ?? "The draft test run could not start.",
                            []));
                    }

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
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
            "/api/workflows/{id}/{version}/export",
            (string id, string version) =>
            {
                try
                {
                    return Results.Ok(builder.ExportPublished(id, version));
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or KeyNotFoundException
                        or IOException
                        or UnauthorizedAccessException)
                {
                    return Failure(exception);
                }
            });
    }

    private static IResult Failure(Exception exception) =>
        exception switch
        {
            KeyNotFoundException => Results.NotFound(new WorkflowErrorResponseDto(
                exception.Message,
                [])),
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
