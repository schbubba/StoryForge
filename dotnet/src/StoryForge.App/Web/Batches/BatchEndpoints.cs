using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Workflows;
using StoryForge.App.Workflows;

namespace StoryForge.App.Web.Batches;

/// <summary>Batch routes. A batch starts child runs and cancels waiting ones.</summary>
internal static class BatchEndpoints
{
    public static void Map(WebApplication app, BatchService batches)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(batches);

        app.MapPost(
                "/api/batches",
                async (
                    BatchCreateRequestDto request,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    try
                    {
                        var created = await batches
                            .CreateAsync(
                                request,
                                cancellationToken,
                                ProjectAccess.UserId(context))
                            .ConfigureAwait(false);
                        return Results.Created($"/api/batches/{created.BatchId}", created);
                    }
                    catch (KeyNotFoundException exception)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                    catch (WorkflowArtifactStagingException exception)
                    {
                        return Results.Json(
                            new WorkflowErrorResponseDto(exception.Message, []),
                            statusCode: exception.StatusCode);
                    }
                    catch (ConnectionException exception)
                    {
                        return ConnectionEndpoints.Failure(exception);
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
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
            "/api/batches",
            (int? limit, int? offset, string? projectId, string? status, HttpContext context) =>
                Results.Ok(batches.List(
                    limit ?? 50,
                    offset ?? 0,
                    projectId,
                    status,
                    ProjectAccess.UserId(context))));

        app.MapGet(
            "/api/batches/{batchId}",
            (string batchId, HttpContext context) =>
                batches.Get(batchId, ProjectAccess.UserId(context)) is { } detail
                    ? Results.Ok(detail)
                    : Results.NotFound(new WorkflowErrorResponseDto(
                        $"Batch '{batchId}' was not found.",
                        [])));

        app.MapPost(
                "/api/batches/{batchId}/cancel",
                (string batchId, HttpContext context) =>
                {
                    try
                    {
                        return Results.Ok(batches.Cancel(
                            batchId,
                            ProjectAccess.UserId(context)));
                    }
                    catch (KeyNotFoundException exception)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Results.Conflict(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                })
            .WithMetadata(new RequiredScope("run"));
    }
}
