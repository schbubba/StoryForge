using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

/// <summary>Host backups. No route returns an absolute path.</summary>
internal static class HostBackupEndpoints
{
    public static void Map(WebApplication app, HostBackupService backups)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(backups);

        app.MapGet(
                "/api/settings/backups",
                () => Results.Ok(new HostBackupListDto(backups.List())))
            .WithMetadata(new RequiredScope("read"));

        app.MapPost(
                "/api/settings/backups",
                async (CancellationToken cancellationToken) => Results.Created(
                    "/api/settings/backups",
                    await backups.CreateAsync(cancellationToken)))
            .WithMetadata(new RequiredScope("admin"));
    }
}
