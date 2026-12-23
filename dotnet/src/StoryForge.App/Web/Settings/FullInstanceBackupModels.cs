namespace StoryForge.App.Web.Settings;

/// <summary>One encrypted full-instance backup file. No absolute path is exposed.</summary>
public sealed record FullBackupEntryDto(
    string BackupId,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    bool Encrypted);

/// <summary>Full-instance backups in the destination directory, newest first.</summary>
public sealed record FullBackupListDto(
    IReadOnlyList<FullBackupEntryDto> Backups);

/// <summary>Read-only overview of full-instance backup schedule, status and archives.</summary>
public sealed record FullInstanceBackupOverviewDto(
    FullBackupStatusDto Status,
    IReadOnlyList<FullBackupEntryDto> Backups);

/// <summary>
/// Sanitized full-instance backup status. It never carries a passphrase, key
/// material or an absolute path.
/// </summary>
public sealed record FullBackupStatusDto(
    bool ScheduleEnabled,
    double IntervalHours,
    int RetentionCount,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt,
    string? LastBackupId,
    long? LastSizeBytes,
    string? LastError,
    DateTimeOffset? NextScheduledAt);

/// <summary>Summary of one validated restore. It never carries an absolute path.</summary>
public sealed record FullBackupRestoreResultDto(
    int FilesRestored,
    bool AuditChainValid,
    long AuditEventsChecked);

internal sealed record FullBackupManifest(
    string Format,
    int Version,
    DateTimeOffset CreatedAt,
    string AppVersion,
    string DotnetVersion,
    IReadOnlyList<string> Excluded,
    FullBackupAuditSummary? Audit,
    IReadOnlyList<FullBackupManifestFile> Files);

internal sealed record FullBackupAuditSummary(
    bool Valid,
    long EventsChecked,
    long FirstSequence,
    long LastSequence);

internal sealed record FullBackupManifestFile(
    string Path,
    long Size,
    string Sha256);
