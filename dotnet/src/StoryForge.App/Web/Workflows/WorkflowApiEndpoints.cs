using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Web.Workflows;

/// <summary>JSON endpoints for workflow discovery, inspection and validation.</summary>
internal static class WorkflowApiEndpoints
{
    public static void Map(WebApplication app, WorkflowApiService workflows)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(workflows);

        app.MapGet("/api/workflows", () => Results.Ok(workflows.List()));

        app.MapGet(
            "/api/workflows/{id}/{version}",
            (string id, string version) =>
            {
                var result = workflows.Find(id, version);
                return result.Package is null
                    ? Results.NotFound(new WorkflowErrorResponseDto(
                        $"Workflow '{id}@{version}' was not found or is not valid.",
                        result.Diagnostics))
                    : Results.Ok(result.Package);
            });

        app.MapPost(
            "/api/workflows/validate",
            (WorkflowValidationRequestDto request) =>
            {
                if (string.IsNullOrWhiteSpace(request.Path))
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        "A package-relative 'path' is required.",
                        []));
                }

                try
                {
                    return Results.Ok(workflows.Validate(request.Path));
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            });

        app.MapGet("/api/workflow-contracts", () => Results.Ok(workflows.Contracts()));

        app.MapGet(
            "/openapi.app.json",
            () => Results.Text(
                WorkflowOpenApi.Document,
                "application/json; charset=utf-8"));
    }
}
