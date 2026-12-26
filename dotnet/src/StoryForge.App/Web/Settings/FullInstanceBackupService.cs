using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Creates, validates and restores encrypted full-instance backups. One backup
/// holds consistent SQLite snapshots of every host and runtime database, host
/// settings, projects, workflows, builder drafts, certificates, the runtime
/// vault files, capabilities and logs. The whole archive is encrypted with
/// AES-256-GCM under a passphrase-derived key before it reaches the destination
/// directory. The older <see cref="HostBackupService"/> stays a partial host
/// backup and is never labeled full-instance.
/// </summary>
internal sealed partial class FullInstanceBackupService
{
    internal const string FormatName = "storyforge-full-instance-backup";
    internal const int FormatVersion = 1;
    internal const string ArchiveExtension = ".sfbackup";

    private const string StatusFileName = "backup-status.json";
    private const string LockFileName = ".full-backup.lock";
    private const string ManifestFileName = "manifest.json";
    private const string CalendarDatabaseName = "calendar.db";

    private static readonly string[] SnapshotDatabases =
    [
        "runs.db",
        "app.db",
        "operations.db",
        "reporting.db",
        CalendarDatabaseName,
        "audit.db",
        "inference.db",
        "rate-limits.db",
    ];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _dataDirectory;
    private readonly string _destinationDirectory;
    private readonly string _statusPath;
    private readonly BackupPolicy _policy;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _lastAttemptAt;

    public FullInstanceBackupService(
        string dataDirectory,
        BackupPolicy? policy = null,
        ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _policy = (policy ?? BackupPolicy.FromEnvironment()).Validate();
        _destinationDirectory = _policy.ResolveDestination(_dataDirectory);
        _statusPath = Path.Combine(_dataDirectory, StatusFileName);
        _logger = logger;
    }

    internal string DestinationDirectory => _destinationDirectory;

    internal BackupPolicy Policy => _policy;

    /// <summary>Every full-instance backup in the destination, newest first.</summary>
    public IReadOnlyList<FullBackupEntryDto> List()
    {
        if (!Directory.Exists(_destinationDirectory))
        {
            return [];
        }

        return new DirectoryInfo(_destinationDirectory)
            .GetFiles("*" + ArchiveExtension)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal)
            .Select(file => new FullBackupEntryDto(
                Path.GetFileNameWithoutExtension(file.Name),
                new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                file.Length,
                true))
            .ToArray();
    }

    /// <summary>Reads the sanitized backup status. Missing status is a default record.</summary>
    public FullBackupStatusDto GetStatus()
    {
        var stored = LoadStoredStatus();
        var nextScheduledAt = _policy.Enabled && stored?.LastAttemptAt is { } attempt
            ? attempt.AddHours(_policy.IntervalHours)
            : (DateTimeOffset?)null;
        return new FullBackupStatusDto(
            _policy.Enabled,
            _policy.IntervalHours,
            _policy.RetentionCount,
            stored?.LastAttemptAt,
            stored?.LastSuccessAt,
            stored?.LastFailureAt,
            stored?.LastBackupId,
            stored?.LastSizeBytes,
            stored?.LastError is null ? null : Sanitize(stored.LastError),
            nextScheduledAt);
    }

    /// <summary>Creates one encrypted full-instance backup with the current UTC time.</summary>
    public Task<FullBackupEntryDto> CreateAsync(CancellationToken cancellationToken = default) =>
        CreateAsync(DateTimeOffset.UtcNow, cancellationToken);

    /// <summary>Creates one encrypted full-instance backup with an explicit time.</summary>
    internal async Task<FullBackupEntryDto> CreateAsync(
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        FileStream? lockHandle = null;
        try
        {
            if (!Directory.Exists(_dataDirectory))
            {
                throw new InvalidOperationException("The data directory does not exist.");
            }

            lockHandle = AcquireLock();
            try
            {
                return await CreateCoreAsync(createdAt, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                RecordFailure(DateTimeOffset.UtcNow, exception);
                throw;
            }
        }
        finally
        {
            lockHandle?.Dispose();
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs a backup when the schedule is enabled and the interval since the
    /// last attempt has elapsed. Returns null when nothing ran.
    /// </summary>
    internal async Task<FullBackupEntryDto?> RunDueAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (!_policy.Enabled)
        {
            return null;
        }

        var lastAttempt = EffectiveLastAttempt(GetStatus());
        if (lastAttempt is { } attempt
            && now < attempt.AddHours(_policy.IntervalHours))
        {
            return null;
        }

        return await CreateAsync(now, cancellationToken).ConfigureAwait(false);
    }

    private DateTimeOffset? EffectiveLastAttempt(FullBackupStatusDto status)
    {
        var persisted = status.LastAttemptAt;
        if (_lastAttemptAt is { } memory
            && (persisted is null || memory > persisted))
        {
            return memory;
        }

        return persisted;
    }

    private void RememberAttempt(DateTimeOffset at)
    {
        if (_lastAttemptAt is null || at > _lastAttemptAt.Value)
        {
            _lastAttemptAt = at;
        }
    }

    /// <summary>
    /// Background schedule loop. It does not block startup and stops cleanly
    /// with the host. Failures are recorded in the status file.
    /// </summary>
    internal async Task RunScheduleLoopAsync(CancellationToken cancellationToken)
    {
        if (!_policy.Enabled)
        {
            return;
        }

        try
        {
            await RunDueAsync(DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // The failure is recorded in backup-status.json; never stop the host.
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await RunDueAsync(DateTimeOffset.UtcNow, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    // The failure is recorded in backup-status.json; keep the loop alive.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private async Task<FullBackupEntryDto> CreateCoreAsync(
        DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var passphrase = _policy.ResolvePassphrase();
        var destination = _destinationDirectory;
        HostPermissions.RestrictDirectory(destination);

        var created = createdAt.ToUniversalTime();
        var backupId = $"full-{created.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)}"
            + $"-{RandomNumberGenerator.GetHexString(8, lowercase: true)}";
        var staging = Path.Combine(
            _dataDirectory,
            $".full-backup-staging-{Guid.NewGuid():N}");
        HostPermissions.RestrictDirectory(staging);
        string? temporaryArchive = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var payload = Path.Combine(staging, "payload");
            HostPermissions.RestrictDirectory(payload);
            var (files, audit) = await BuildPayloadAsync(payload, created, cancellationToken)
                .ConfigureAwait(false);
            var manifest = new FullBackupManifest(
                FormatName,
                FormatVersion,
                created,
                HostVersion.Current,
                Environment.Version.ToString(),
                [
                    "backups/",
                    "diagnostics/",
                    ".backup-staging-*/",
                    ".full-backup-staging-*/",
                    StatusFileName,
                    LockFileName,
                    "setup-token",
                ],
                audit,
                files);
            await File.WriteAllTextAsync(
                    Path.Combine(payload, ManifestFileName),
                    JsonSerializer.Serialize(manifest, Json),
                    cancellationToken)
                .ConfigureAwait(false);
            RestrictTree(payload);

            var rawArchive = Path.Combine(staging, "payload.zip");
            ZipFile.CreateFromDirectory(
                payload,
                rawArchive,
                CompressionLevel.Optimal,
                includeBaseDirectory: false);
            var rawBytes = await File.ReadAllBytesAsync(rawArchive, cancellationToken)
                .ConfigureAwait(false);
            var encrypted = EncryptArchive(rawBytes, passphrase);
            Array.Clear(rawBytes);

            var archivePath = Path.Combine(destination, backupId + ArchiveExtension);
            temporaryArchive = Path.Combine(
                destination,
                $".{backupId}{ArchiveExtension}.tmp-{Guid.NewGuid():N}");
            await File.WriteAllBytesAsync(temporaryArchive, encrypted, cancellationToken)
                .ConfigureAwait(false);
            HostPermissions.RestrictFile(temporaryArchive);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryArchive, archivePath, overwrite: false);
            temporaryArchive = null;
            HostPermissions.RestrictFile(archivePath);

            PruneRetention(destination);
            var size = new FileInfo(archivePath).Length;
            var entry = new FullBackupEntryDto(backupId, created, size, true);
            RememberAttempt(created);
            SaveStatus(status => status with
            {
                LastAttemptAt = created,
                LastSuccessAt = created,
                LastBackupId = backupId,
                LastSizeBytes = size,
                LastError = null,
            });
            return entry;
        }
        finally
        {
            if (temporaryArchive is not null)
            {
                TryDeleteFile(temporaryArchive);
            }

            TryDeleteDirectory(staging);
        }
    }

    private async Task<(IReadOnlyList<FullBackupManifestFile> Files, FullBackupAuditSummary? Audit)>
        BuildPayloadAsync(
            string payload,
            DateTimeOffset createdAt,
            CancellationToken cancellationToken)
    {
        _ = createdAt;
        FullBackupAuditSummary? audit = null;
        foreach (var databaseName in SnapshotDatabases)
        {
            var source = Path.Combine(_dataDirectory, databaseName);
            if (!File.Exists(source))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (databaseName == "audit.db")
            {
                var before = AuditIntegrityVerifier.VerifyFile(source);
                if (!before.Valid)
                {
                    throw new InvalidDataException(
                        "The audit database failed integrity verification: "
                        + before.Failure);
                }

                CopyDatabase(source, Path.Combine(payload, databaseName));
                var after = AuditIntegrityVerifier.VerifyFile(
                    Path.Combine(payload, databaseName));
                if (!after.Valid)
                {
                    throw new InvalidDataException(
                        "The copied audit database failed integrity verification: "
                        + after.Failure);
                }

                audit = new FullBackupAuditSummary(
                    after.Valid,
                    after.EventsChecked,
                    after.FirstSequence,
                    after.LastSequence);
            }
            else
            {
                var destinationPath = Path.Combine(payload, databaseName);
                CopyDatabase(source, destinationPath);
                CheckDatabaseIntegrity(destinationPath, databaseName);
            }
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(_dataDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry);
            if (ShouldExcludeTopLevel(name))
            {
                continue;
            }

            var target = Path.Combine(payload, name);
            if (Directory.Exists(entry))
            {
                var excludedNested = name.Equals(
                        "workflow-builder",
                        StringComparison.OrdinalIgnoreCase)
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        WorkflowStorageLayout.TemporaryDirectoryName,
                    }
                    : null;
                CopyTree(entry, target, excludedNested);
            }
            else if (File.Exists(entry))
            {
                if (IsReparsePoint(entry))
                {
                    continue;
                }

                File.Copy(entry, target, overwrite: true);
            }
        }

        var files = new List<FullBackupManifestFile>();
        foreach (var path in Directory
                     .EnumerateFiles(payload, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(payload, path).Replace('\\', '/');
            if (relative == ManifestFileName)
            {
                continue;
            }

            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)
                    .ConfigureAwait(false))
                .ToLowerInvariant();
            files.Add(new FullBackupManifestFile(
                relative,
                stream.Length,
                hash));
        }

        return (files, audit);
    }

    private bool ShouldExcludeTopLevel(string name)
    {
        if (name.Equals("backups", StringComparison.OrdinalIgnoreCase)
            || name.Equals("diagnostics", StringComparison.OrdinalIgnoreCase)
            || name.Equals(StatusFileName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(LockFileName, StringComparison.OrdinalIgnoreCase)
            || name.Equals("setup-token", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".full-backup-staging-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".backup-staging-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SnapshotDatabases.Any(database => name.Equals(
                database,
                StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-journal", StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyDatabase(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var from = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = source,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        from.Open();
        using var to = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = destination,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());
        to.Open();
        from.BackupDatabase(to);
    }

    private static void CheckDatabaseIntegrity(string path, string name)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA integrity_check;";
            var result = command.ExecuteScalar() as string;
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"The database '{name}' failed integrity verification.");
            }
        }

        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA foreign_key_check;";
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                throw new InvalidDataException(
                    $"The database '{name}' failed foreign key verification.");
            }
        }
    }

    private static void CopyTree(
        string source,
        string destination,
        IReadOnlySet<string>? excludedDirectoryNames)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if (IsReparsePoint(file))
            {
                continue;
            }

            File.Copy(
                file,
                Path.Combine(destination, Path.GetFileName(file)),
                overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (excludedDirectoryNames?.Contains(name) == true || IsReparsePoint(directory))
            {
                continue;
            }

            CopyTree(
                directory,
                Path.Combine(destination, name),
                excludedDirectoryNames);
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void RestrictTree(string root)
    {
        HostPermissions.RestrictDirectory(root);
        foreach (var directory in Directory.EnumerateDirectories(
                     root,
                     "*",
                     SearchOption.AllDirectories))
        {
            HostPermissions.RestrictDirectory(directory);
        }

        foreach (var file in Directory.EnumerateFiles(
                     root,
                     "*",
                     SearchOption.AllDirectories))
        {
            HostPermissions.RestrictFile(file);
        }
    }

    private void PruneRetention(string destination)
    {
        var files = new DirectoryInfo(destination)
            .GetFiles("*" + ArchiveExtension)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal)
            .ToArray();
        foreach (var file in files.Skip(_policy.RetentionCount))
        {
            TryDeleteFile(file.FullName);
        }
    }

    private FileStream AcquireLock()
    {
        var path = Path.Combine(_dataDirectory, LockFileName);
        try
        {
            var stream = new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
            HostPermissions.RestrictFile(path);
            return stream;
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException(
                "Another full-instance backup or restore is already running.",
                exception);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
