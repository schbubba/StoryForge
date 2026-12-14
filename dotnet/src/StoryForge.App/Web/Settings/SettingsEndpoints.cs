using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>Safe host settings. Secret and path values never appear here.</summary>
internal static class SettingsEndpoints
{
    public static void Map(WebApplication app, HostSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(settings);

        app.MapGet("/api/settings", () => Results.Ok(settings.Get()))
            .WithMetadata(new RequiredScope("read"));

        app.MapPatch(
            "/api/settings",
            (HostSettingsUpdateRequestDto request) =>
            {
                try
                {
                    return Results.Ok(settings.Update(request));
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
            .WithMetadata(new RequiredScope("admin"));
    }
}
