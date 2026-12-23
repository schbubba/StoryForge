using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Read-only full-instance backup status and archive list for the Settings UI.
/// No route accepts a passphrase and no route returns a secret or absolute path.
/// Restore stays CLI-only.
/// </summary>
internal static class FullInstanceBackupEndpoints
{
    public static void Map(WebApplication app, FullInstanceBackupService backups)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(backups);

        app.MapGet(
                "/api/settings/full-instance-backups",
                () => Results.Ok(
                    new FullInstanceBackupOverviewDto(
                        backups.GetStatus(),
                        backups.List())))
            .WithMetadata(new RequiredScope("read"));
    }
}
