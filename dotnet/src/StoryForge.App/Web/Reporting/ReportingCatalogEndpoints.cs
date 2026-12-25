using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.Conductor.Projects;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>Read-only catalog metadata for catalog-driven report definition editors.</summary>
internal static class ReportingCatalogEndpoints
{
    public static void Map(
        WebApplication app,
        ProjectStore? projects = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet(
            "/api/organizations/{organizationId}/reporting/catalog",
            (string organizationId) =>
            {
                try
                {
                    var catalog = ReportCatalogDefaults.Create();
                    return Results.Ok(CatalogResponse(
                        catalog,
                        dataset => dataset.Id.StartsWith("operations.", StringComparison.Ordinal)));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            "/api/projects/{projectId}/reporting/catalog",
            (string projectId) =>
            {
                try
                {
                    if (projects is not null && projects.Get(projectId) is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    var catalog = ReportCatalogDefaults.Create();
                    return Results.Ok(CatalogResponse(
                        catalog,
                        dataset => dataset.Id.StartsWith("project.", StringComparison.Ordinal)
                            || dataset.Id.StartsWith("operations.", StringComparison.Ordinal)));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static ReportCatalogResponseDto CatalogResponse(
        ReportCatalog catalog,
        Func<ReportDatasetDescriptor, bool> filter) =>
        new(
            catalog with
            {
                Datasets = catalog.Datasets.Where(filter).ToArray(),
            },
            ReportingGenerationService.SupportedFormats);
}
