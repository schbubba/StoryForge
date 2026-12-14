using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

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
                (BatchCreateRequestDto request) =>
                {
                    try
                    {
                        var created = batches.Create(request);
                        return Results.Created($"/api/batches/{created.BatchId}", created);
                    }
                    catch (KeyNotFoundException exception)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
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
            (int? limit, int? offset, string? projectId, string? status) =>
                Results.Ok(batches.List(limit ?? 50, offset ?? 0, projectId, status)));

        app.MapGet(
            "/api/batches/{batchId}",
            (string batchId) =>
                batches.Get(batchId) is { } detail
                    ? Results.Ok(detail)
                    : Results.NotFound(new WorkflowErrorResponseDto(
                        $"Batch '{batchId}' was not found.",
                        [])));

        app.MapPost(
                "/api/batches/{batchId}/cancel",
                (string batchId) =>
                {
                    try
                    {
                        return Results.Ok(batches.Cancel(batchId));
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
