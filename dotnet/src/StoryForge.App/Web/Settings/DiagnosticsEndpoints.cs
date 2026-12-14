using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>Diagnostics bundles. The file holds logs, so every route is admin.</summary>
internal static class DiagnosticsEndpoints
{
    public static void Map(WebApplication app, DiagnosticsBundleService service)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);

        app.MapPost(
                "/api/settings/diagnostics",
                async (CancellationToken cancellationToken) =>
                    Results.Ok(await service.CreateAsync(cancellationToken)))
            .WithMetadata(new RequiredScope("admin"));

        app.MapGet(
                "/api/settings/diagnostics/{bundleId}",
                (string bundleId) =>
                {
                    var path = service.FindBundle(bundleId);
                    return path is null
                        ? Results.NotFound(new WorkflowErrorResponseDto(
                            "The diagnostics bundle was not found or has expired.",
                            []))
                        : Results.File(path, "application/json", bundleId + ".json");
                })
            .WithMetadata(new RequiredScope("admin"));
    }
}
