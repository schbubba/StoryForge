namespace StoryForge.App.Web.Settings;

/// <summary>One host backup. It never carries an absolute path.</summary>
public sealed record HostBackupDto(
    string BackupId,
    DateTimeOffset CreatedAt,
    long SizeBytes);

/// <summary>Every backup on this host, newest first.</summary>
public sealed record HostBackupListDto(
    IReadOnlyList<HostBackupDto> Backups);
