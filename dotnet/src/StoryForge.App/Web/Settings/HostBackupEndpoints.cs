using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

/// <summary>Host backups. No route returns an absolute path.</summary>
internal static class HostBackupEndpoints
{
    public static void Map(
        WebApplication app,
        HostBackupService backups,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(backups);

        app.MapGet(
                "/api/settings/backups",
                () => Results.Ok(new HostBackupListDto(backups.List())))
            .WithMetadata(new RequiredScope("read"));

        app.MapPost(
                "/api/settings/backups",
                async (HttpContext context, CancellationToken cancellationToken) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var backup = await backups.CreateAsync(cancellationToken);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "host.backup.created",
                        "administration",
                        "create_backup",
                        "success",
                        "info",
                        "host_backup",
                        backup.BackupId,
                        new
                        {
                            backupId = backup.BackupId,
                            sizeBytes = backup.SizeBytes,
                        });
                    return Results.Created("/api/settings/backups", backup);
                })
            .WithMetadata(new RequiredScope("admin"));
    }
}
