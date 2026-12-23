using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Workflows;

/// <summary>JSON endpoints for workflow discovery, inspection and validation.</summary>
internal static class WorkflowApiEndpoints
{
    public static void Map(
        WebApplication app,
        WorkflowApiService workflows,
        RbacService? rbac = null,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(workflows);

        app.MapGet(
            "/api/workflows",
            (HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                return Results.Ok(workflows.List(organizationId));
            });

        app.MapGet(
            "/api/workflows/{id}/{version}",
            (string id, string version, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                var result = workflows.Find(organizationId, id, version);
                return result.Package is null
                    ? Results.NotFound(new WorkflowErrorResponseDto(
                        $"Workflow '{id}@{version}' was not found or is not valid.",
                        result.Diagnostics))
                    : Results.Ok(result.Package);
            });

        app.MapPost(
            "/api/workflows/validate",
            (WorkflowValidationRequestDto request, HttpContext context) =>
            {
                if (WorkflowEndpointSupport.RequireActiveOrganization(
                        context,
                        rbac,
                        out var organizationId) is { } problem)
                {
                    return problem;
                }

                if (string.IsNullOrWhiteSpace(request.Path))
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        "A package-relative 'path' is required.",
                        []));
                }

                try
                {
                    var validation = workflows.Validate(
                        organizationId,
                        request.Path,
                        request.Scope);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "workflow.package.validated",
                        "workflows",
                        "validate",
                        validation.Valid ? "success" : "failure",
                        "info",
                        "workflow",
                        validation.Id,
                        new
                        {
                            scope = request.Scope,
                            valid = validation.Valid,
                            workflowId = validation.Id,
                            workflowVersion = validation.Version,
                            diagnosticCount = validation.Diagnostics.Count,
                        },
                        bestEffort: true);
                    return Results.Ok(validation);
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
