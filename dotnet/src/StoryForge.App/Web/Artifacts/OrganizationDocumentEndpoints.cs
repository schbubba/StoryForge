using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Artifacts;

/// <summary>Read endpoints for the separate organization document boundary.</summary>
internal static class OrganizationDocumentEndpoints
{
    public static void Map(
        WebApplication app,
        OrganizationDocumentApi documents,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(documents);

        app.MapGet(
            "/api/organizations/{organizationId}/documents",
            (string organizationId, int? limit, int? offset) =>
            {
                try
                {
                    return Results.Ok(
                        documents.List(organizationId, limit ?? 200, offset ?? 0));
                }
                catch (ArgumentException)
                {
                    return NotFound("Organization documents were not found.");
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/documents/{artifactId}/versions/{version:int}",
            (string organizationId, string artifactId, int version) =>
            {
                try
                {
                    var detail = documents.Get(organizationId, artifactId, version);
                    return detail is null
                        ? NotFound($"Document '{artifactId}@{version}' was not found.")
                        : Results.Ok(detail);
                }
                catch (ArgumentException)
                {
                    return NotFound($"Document '{artifactId}@{version}' was not found.");
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/documents/{artifactId}/versions/{version:int}/content",
            (string organizationId, string artifactId, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var content = documents.Content(organizationId, artifactId, version);
                    if (content is null)
                    {
                        return NotFound($"Document '{artifactId}@{version}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "report.document.downloaded",
                        "data_access",
                        "download",
                        "success",
                        "info",
                        "organization_document",
                        $"{organizationId}/{artifactId}@{version}",
                        new
                        {
                            organizationId,
                            artifactId,
                            version,
                            mediaType = content.MediaType,
                            byteLength = content.Bytes.Length,
                        });
                    return Results.File(
                        content.Bytes,
                        content.MediaType,
                        content.FileName,
                        enableRangeProcessing: true);
                }
                catch (ArgumentException)
                {
                    return NotFound($"Document '{artifactId}@{version}' was not found.");
                }
                catch (ArtifactContentUnreadableException exception)
                {
                    return Results.Json(
                        new WorkflowErrorResponseDto(exception.Message, []),
                        statusCode: StatusCodes.Status500InternalServerError);
                }
            });
    }

    private static IResult NotFound(string message) =>
        Results.NotFound(new WorkflowErrorResponseDto(message, []));
}
