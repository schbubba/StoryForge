using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>Safe host settings. Secret and path values never appear here.</summary>
internal static class SettingsEndpoints
{
    public static void Map(
        WebApplication app,
        HostSettingsService settings,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(settings);

        app.MapGet("/api/settings", () => Results.Ok(settings.Get()))
            .WithMetadata(new RequiredScope("read"));

        app.MapPatch(
            "/api/settings",
            (HostSettingsUpdateRequestDto request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var snapshot = settings.Snapshot();
                    var before = settings.Get();
                    var updated = settings.Update(request);
                    var changed = new List<string>();
                    if (before.SecurityMode != updated.SecurityMode)
                    {
                        changed.Add("securityMode");
                    }

                    if (before.Host != updated.Host)
                    {
                        changed.Add("host");
                    }

                    if (before.Port != updated.Port)
                    {
                        changed.Add("port");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "settings.updated",
                        "administration",
                        "update",
                        "success",
                        "warning",
                        "host_settings",
                        "host",
                        new
                        {
                            changed,
                            before = new
                            {
                                securityMode = before.SecurityMode,
                                host = before.Host,
                                port = before.Port,
                            },
                            after = new
                            {
                                securityMode = updated.SecurityMode,
                                host = updated.Host,
                                port = updated.Port,
                            },
                        },
                        rollback: () => settings.Restore(snapshot));
                    return Results.Ok(updated);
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
