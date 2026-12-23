using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
internal sealed class FullInstanceBackupService
{
    internal const string FormatName = "storyforge-full-instance-backup";
    internal const int FormatVersion = 1;
    internal const string ArchiveExtension = ".sfbackup";

    private const string ArchiveMagic = "SFRGFBK1";
    private const int ArchiveHeaderVersion = 1;
    private const int KdfIterations = 310_000;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int KeyBytes = 32;
    private const int HeaderLength = 8 + 4 + 4 + SaltBytes + NonceBytes;
    private const string StatusFileName = "backup-status.json";
    private const string LockFileName = ".full-backup.lock";
    private const string ManifestFileName = "manifest.json";

    private static readonly string[] SnapshotDatabases =
    [
        "runs.db",
        "app.db",
        "operations.db",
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

    /// <summary>
    /// Reads status for a diagnostics bundle without requiring the current
    /// process to hold the backup policy or passphrase.
    /// </summary>
    internal static FullBackupStatusDto? ReadStatusForDiagnostics(string dataDirectory)
    {
        try
        {
            var root = Path.GetFullPath(dataDirectory);
            var path = Path.Combine(root, StatusFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            var stored = JsonSerializer.Deserialize<FullBackupStatusDto>(
                File.ReadAllText(path),
                Json);
            if (stored is null)
            {
                return null;
            }

            if (stored.LastError is { } error)
            {
                stored = stored with
                {
                    LastError = SecretRedaction
                        .Redact(error.Replace(root, "~", StringComparison.OrdinalIgnoreCase)),
                };
            }

            return stored;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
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

    /// <summary>
    /// Restores one encrypted full-instance archive into an absent or empty
    /// data directory. Validation completes in a sibling staging directory
    /// before anything is committed, so a failed restore leaves the target
    /// untouched. This never restores over a live data directory.
    /// </summary>
    public static FullBackupRestoreResultDto Restore(
        string archivePath,
        string dataDirectory,
        string? passphraseFile = null,
        BackupPolicy? policy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var policyToUse = (policy ?? BackupPolicy.FromEnvironment()).Validate();
        var passphrase = policyToUse.ResolvePassphrase(passphraseFile);
        var sourcePath = Path.GetFullPath(archivePath);
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                "The full-instance backup file was not found.",
                sourcePath);
        }

        var destination = Path.GetFullPath(dataDirectory);
        if (File.Exists(destination))
        {
            throw new IOException(
                "The restore destination exists and is not a directory. "
                + "Choose an empty data directory.");
        }

        if (Directory.Exists(destination)
            && Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new InvalidOperationException(
                "The restore destination is not empty. Stop the host and move "
                + "the live data directory aside before restoring.");
        }

        var parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException(
                "The restore destination has no parent directory.");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(
            parent,
            $".storyforge-restore-{Guid.NewGuid():N}");
        HostPermissions.RestrictDirectory(staging);
        var payload = Path.Combine(staging, "payload");
        byte[]? plaintext = null;
        try
        {
            var archiveBytes = File.ReadAllBytes(sourcePath);
            plaintext = DecryptArchive(archiveBytes, passphrase);
            if (plaintext.LongLength > int.MaxValue)
            {
                throw new InvalidDataException("The backup archive is too large.");
            }

            Directory.CreateDirectory(payload);
            ExtractSafely(plaintext, payload);
            var manifest = ValidatePayload(payload, out var auditReport, out var auditValid);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                if (Directory.EnumerateFileSystemEntries(destination).Any())
                {
                    throw new InvalidOperationException(
                        "The restore destination is not empty. Stop the host and "
                        + "move the live data directory aside before restoring.");
                }

                Directory.Delete(destination);
            }

            Directory.Move(payload, destination);
            HostPermissions.RestrictDirectory(destination);
            RestrictTree(destination);
            return new FullBackupRestoreResultDto(
                manifest.Files.Count,
                auditValid,
                auditReport?.EventsChecked ?? 0);
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            TryDeleteDirectory(staging);
        }
    }

    private static void ExtractSafely(byte[] zipBytes, string payload)
    {
        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var root = Path.GetFullPath(payload);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.EndsWith('/'))
            {
                continue;
            }

            if (name.StartsWith('/')
                || name.Contains('\0')
                || Path.IsPathRooted(name)
                || name.Split('/').Any(segment => segment == ".."))
            {
                throw new InvalidDataException(
                    "The backup archive contains a path outside the restore directory.");
            }

            var target = Path.GetFullPath(
                Path.Combine(payload, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException(
                    "The backup archive contains a path outside the restore directory.");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new InvalidDataException(
                    "The backup archive contains duplicate paths.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(
                target,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            input.CopyTo(output);
        }
    }

    private static FullBackupManifest ValidatePayload(
        string payload,
        out AuditIntegrityReport? auditReport,
        out bool auditValid)
    {
        auditReport = null;
        auditValid = true;
        var manifestPath = Path.Combine(payload, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidDataException(
                "The backup archive has no manifest file.");
        }

        FullBackupManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<FullBackupManifest>(
                    File.ReadAllText(manifestPath),
                    Json)
                ?? throw new InvalidDataException("The backup manifest is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The backup manifest is not valid JSON.", exception);
        }

        if (!string.Equals(manifest.Format, FormatName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"The backup format '{manifest.Format}' is not a full-instance backup.");
        }

        if (manifest.Version != FormatVersion)
        {
            throw new InvalidDataException(
                $"The full-instance backup version {manifest.Version} is not supported; "
                + $"this host reads version {FormatVersion}.");
        }

        if (manifest.Files is null)
        {
            throw new InvalidDataException("The backup manifest has no file list.");
        }

        var root = Path.GetFullPath(payload);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Path)
                || file.Path.Contains('\\')
                || file.Path.StartsWith('/')
                || Path.IsPathRooted(file.Path)
                || file.Path.Split('/').Any(segment => segment is ".." or "." or ""))
            {
                throw new InvalidDataException(
                    "The backup manifest contains an unsafe file path.");
            }

            if (!expected.Add(file.Path))
            {
                throw new InvalidDataException(
                    "The backup manifest contains a duplicate file path.");
            }

            var path = Path.GetFullPath(
                Path.Combine(payload, file.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException(
                    "The backup manifest contains a path outside the payload.");
            }

            if (!File.Exists(path))
            {
                throw new InvalidDataException(
                    $"The backup is missing the file '{file.Path}'.");
            }

            var info = new FileInfo(path);
            if (info.Length != file.Size)
            {
                throw new InvalidDataException(
                    $"The backup file '{file.Path}' has an unexpected size.");
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"The backup file '{file.Path}' failed its SHA-256 check.");
            }
        }

        var actualFiles = Directory
            .EnumerateFiles(payload, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(payload, path).Replace('\\', '/'))
            .Where(relative => relative != ManifestFileName)
            .ToHashSet(StringComparer.Ordinal);
        if (!actualFiles.SetEquals(expected))
        {
            throw new InvalidDataException(
                "The backup files do not match the manifest file list.");
        }

        foreach (var database in expected.Where(path => !path.Contains('/')
                     && SnapshotDatabases.Contains(path, StringComparer.OrdinalIgnoreCase)))
        {
            var path = Path.Combine(payload, database);
            if (database.Equals("audit.db", StringComparison.OrdinalIgnoreCase))
            {
                auditReport = AuditIntegrityVerifier.VerifyFile(path);
                if (!auditReport.Valid)
                {
                    throw new InvalidDataException(
                        "The restored audit database failed integrity verification: "
                        + auditReport.Failure);
                }

                if (manifest.Audit is null
                    || !manifest.Audit.Valid
                    || manifest.Audit.EventsChecked != auditReport.EventsChecked)
                {
                    throw new InvalidDataException(
                        "The audit summary in the backup manifest does not match the audit database.");
                }

                auditValid = true;
            }
            else
            {
                CheckDatabaseIntegrity(path, database);
            }
        }

        if (manifest.Audit is { Valid: false })
        {
            throw new InvalidDataException("The backup manifest audit summary is invalid.");
        }

        VerifyOrganizationReferences(payload);
        return manifest;
    }

    /// <summary>
    /// Verifies that every restored project still points at an organization in
    /// the restored security database, so a backup cannot mix a project into an
    /// unknown ownership scope. Older databases without these tables are
    /// skipped.
    /// </summary>
    private static void VerifyOrganizationReferences(string payload)
    {
        var runsPath = Path.Combine(payload, "runs.db");
        if (!File.Exists(runsPath))
        {
            return;
        }

        var projectOrganizationIds = new HashSet<string>(StringComparer.Ordinal);
        using (var runs = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = runsPath,
                       Mode = SqliteOpenMode.ReadOnly,
                       Pooling = false,
                   }.ToString()))
        {
            runs.Open();
            if (!TableExists(runs, "projects") || !ColumnExists(runs, "projects", "organization_id"))
            {
                return;
            }

            using var command = runs.CreateCommand();
            command.CommandText =
                "SELECT DISTINCT organization_id FROM projects "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                projectOrganizationIds.Add(reader.GetString(0));
            }
        }

        if (projectOrganizationIds.Count == 0)
        {
            return;
        }

        var appPath = Path.Combine(payload, "app.db");
        var organizations = new HashSet<string>(StringComparer.Ordinal);
        if (File.Exists(appPath))
        {
            using var app = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = appPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            app.Open();
            if (TableExists(app, "organizations"))
            {
                using var command = app.CreateCommand();
                command.CommandText = "SELECT organization_id FROM organizations;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        organizations.Add(reader.GetString(0));
                    }
                }
            }
        }

        if (projectOrganizationIds.Any(id => !organizations.Contains(id)))
        {
            throw new InvalidDataException(
                "The restored data contains a project whose organization is missing.");
        }
    }

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    internal static byte[] EncryptArchive(byte[] payload, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(passphrase);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var header = BuildHeader(ArchiveHeaderVersion, KdfIterations, salt, nonce);
        var key = DeriveKey(passphrase, salt, KdfIterations);
        try
        {
            var ciphertext = new byte[payload.Length];
            var tag = new byte[TagBytes];
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, payload, ciphertext, tag, header);
            var output = new byte[HeaderLength + ciphertext.Length + TagBytes];
            header.CopyTo(output, 0);
            ciphertext.CopyTo(output, HeaderLength);
            tag.CopyTo(output, HeaderLength + ciphertext.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static byte[] DecryptArchive(byte[] archive, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(passphrase);
        if (archive.Length < HeaderLength + TagBytes + 1)
        {
            throw new InvalidDataException(
                "The backup archive is truncated or not a full-instance backup.");
        }

        if (!archive.AsSpan(0, 8).SequenceEqual(Encoding.ASCII.GetBytes(ArchiveMagic)))
        {
            throw new InvalidDataException(
                "The file is not a StoryForge full-instance backup.");
        }

        var version = BinaryPrimitives.ReadInt32BigEndian(archive.AsSpan(8, 4));
        if (version != ArchiveHeaderVersion)
        {
            throw new InvalidDataException(
                $"The full-instance backup version {version} is not supported.");
        }

        var iterations = BinaryPrimitives.ReadInt32BigEndian(archive.AsSpan(12, 4));
        if (iterations is < 10_000 or > 2_000_000)
        {
            throw new InvalidDataException(
                "The backup archive has an unsupported key derivation setting.");
        }

        var salt = archive.AsSpan(16, SaltBytes).ToArray();
        var nonce = archive.AsSpan(16 + SaltBytes, NonceBytes).ToArray();
        var header = archive.AsSpan(0, HeaderLength).ToArray();
        var ciphertextLength = archive.Length - HeaderLength - TagBytes;
        var ciphertext = archive.AsSpan(HeaderLength, ciphertextLength).ToArray();
        var tag = archive.AsSpan(HeaderLength + ciphertextLength, TagBytes).ToArray();
        var plaintext = new byte[ciphertextLength];
        var key = DeriveKey(passphrase, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, header);
            return plaintext;
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException(
                "The backup passphrase is wrong or the archive was modified.",
                exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] BuildHeader(
        int version,
        int iterations,
        byte[] salt,
        byte[] nonce)
    {
        var header = new byte[HeaderLength];
        Encoding.ASCII.GetBytes(ArchiveMagic).CopyTo(header, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8, 4), version);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12, 4), iterations);
        salt.CopyTo(header, 16);
        nonce.CopyTo(header, 16 + SaltBytes);
        return header;
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
    {
        var bytes = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                bytes,
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                KeyBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private FullBackupStatusDto? LoadStoredStatus()
    {
        try
        {
            if (!File.Exists(_statusPath))
            {
                return null;
            }

            return JsonSerializer.Deserialize<FullBackupStatusDto>(
                File.ReadAllText(_statusPath),
                Json);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveStatus(Func<FullBackupStatusDto, FullBackupStatusDto> update)
    {
        string? temporary = null;
        try
        {
            HostPermissions.RestrictDirectory(_dataDirectory);
            var current = LoadStoredStatus() ?? new FullBackupStatusDto(
                _policy.Enabled,
                _policy.IntervalHours,
                _policy.RetentionCount,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
            var next = update(current) with
            {
                ScheduleEnabled = _policy.Enabled,
                IntervalHours = _policy.IntervalHours,
                RetentionCount = _policy.RetentionCount,
            };
            next = next with
            {
                NextScheduledAt = _policy.Enabled && next.LastAttemptAt is { } attempt
                    ? attempt.AddHours(_policy.IntervalHours)
                    : null,
            };
            temporary = _statusPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
            HostPermissions.RestrictFile(temporary);
            File.Move(temporary, _statusPath, overwrite: true);
            temporary = null;
            HostPermissions.RestrictFile(_statusPath);
        }
        catch (IOException exception)
        {
            ReportStatusSaveFailure(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            ReportStatusSaveFailure(exception);
        }
        finally
        {
            if (temporary is not null)
            {
                TryDeleteFile(temporary);
            }
        }
    }

    private void ReportStatusSaveFailure(Exception exception)
    {
        _logger?.LogWarning(
            "Full-instance backup status could not be saved ({Type}): {Message} "
            + "The in-memory attempt time still prevents a tight retry loop.",
            exception.GetType().Name,
            Sanitize(exception.Message));
    }

    private void RecordFailure(DateTimeOffset at, Exception exception)
    {
        RememberAttempt(at);
        var message = exception is InvalidDataException
            or InvalidOperationException
            or ArgumentException
            or FileNotFoundException
            or IOException
            ? exception.Message
            : exception.GetType().Name;
        var clean = Sanitize(message);
        if (clean.Length > 300)
        {
            clean = clean[..300];
        }

        SaveStatus(status => status with
        {
            LastAttemptAt = at,
            LastFailureAt = at,
            LastError = clean,
        });
    }

    private string Sanitize(string text)
    {
        var clean = text;
        foreach (var path in new[]
                 {
                     _dataDirectory,
                     _destinationDirectory,
                     Path.GetDirectoryName(_dataDirectory) ?? string.Empty,
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     Environment.GetEnvironmentVariable("HOME") ?? string.Empty,
                     Environment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty,
                 })
        {
            if (!string.IsNullOrWhiteSpace(path) && path.Length > 1)
            {
                clean = clean.Replace(path, "~", StringComparison.OrdinalIgnoreCase);
            }
        }

        clean = Regex.Replace(
            clean,
            @"(?:[A-Za-z]:\\|/)[^\s""']+",
            "~",
            RegexOptions.CultureInvariant);
        return SecretRedaction.Redact(clean);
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
