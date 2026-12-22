using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Writes and lists host backups under <c>data/backups</c>. One backup holds a
/// consistent copy of the app, run and operations databases, the host settings,
/// the project files, organization workflow packages and builder drafts. No
/// absolute path leaves the service.
/// </summary>
internal sealed class HostBackupService
{
    private const string FormatName = "storyforge-host-backup";
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _dataDirectory;
    private readonly string _backupsDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HostBackupService(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _backupsDirectory = Path.Combine(_dataDirectory, "backups");
    }

    /// <summary>Every backup file, newest first. A missing directory is empty.</summary>
    public IReadOnlyList<HostBackupDto> List()
    {
        if (!Directory.Exists(_backupsDirectory))
        {
            return [];
        }

        return new DirectoryInfo(_backupsDirectory)
            .GetFiles("*.zip")
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal)
            .Select(file => new HostBackupDto(
                Path.GetFileNameWithoutExtension(file.Name),
                new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                file.Length))
            .ToArray();
    }

    /// <summary>Writes one backup and returns its metadata.</summary>
    public Task<HostBackupDto> CreateAsync(CancellationToken cancellationToken = default) =>
        CreateAsync(null, cancellationToken);

    /// <summary>Internal overload with a hook for staging-permission tests.</summary>
    internal Task<HostBackupDto> CreateAsync(
        Action<string>? stagingReady,
        CancellationToken cancellationToken = default) =>
        CreateCoreAsync(stagingReady, cancellationToken);

    private async Task<HostBackupDto> CreateCoreAsync(
        Action<string>? stagingReady,
        CancellationToken cancellationToken)
    {
        // Two requests must not share a staging directory or an archive name.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HostPermissions.RestrictDirectory(_backupsDirectory);

            var createdAt = DateTimeOffset.UtcNow;
            var backupId = $"backup-{createdAt.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)}"
                + $"-{NewSuffix()}";
            var staging = Path.Combine(
                _dataDirectory,
                $".backup-staging-{Guid.NewGuid():N}");
            HostPermissions.RestrictDirectory(staging);
            try
            {
                // A database copy is consistent even while the host is writing.
                // The copied runs database drops diagnostic history; restore
                // leaves live diagnostics to normal startup initialization.
                CopyDatabase(
                    Path.Combine(_dataDirectory, "runs.db"),
                    Path.Combine(staging, "runs.db"),
                    scrubDiagnosticOccurrences: true);
                CopyDatabase(
                    Path.Combine(_dataDirectory, "app.db"),
                    Path.Combine(staging, "app.db"),
                    scrubConnectionTables: true);
                // Operations business data, including typed records and the
                // operational timeline, is part of the host backup. Project
                // backups stay project-only and never include it.
                CopyDatabase(
                    Path.Combine(_dataDirectory, WebCommand.OperationsDatabaseFileName),
                    Path.Combine(staging, WebCommand.OperationsDatabaseFileName));

                var settings = Path.Combine(_dataDirectory, "host-settings.json");
                if (File.Exists(settings))
                {
                    File.Copy(settings, Path.Combine(staging, "host-settings.json"));
                }

                var projects = Path.Combine(_dataDirectory, "projects");
                if (Directory.Exists(projects))
                {
                    CopyDirectory(projects, Path.Combine(staging, "projects"));
                }

                var workflows = WorkflowStorageLayout.DataWorkflowsDirectory(_dataDirectory);
                if (Directory.Exists(workflows))
                {
                    CopyDirectory(workflows, Path.Combine(staging, "workflows"));
                }

                var workflowBuilder = WorkflowStorageLayout.WorkflowBuilderDirectory(_dataDirectory);
                if (Directory.Exists(workflowBuilder))
                {
                    CopyDirectory(
                        workflowBuilder,
                        Path.Combine(staging, "workflow-builder"),
                        excludedDirectoryNames: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        {
                            WorkflowStorageLayout.TemporaryDirectoryName,
                        });
                }

                await File.WriteAllTextAsync(
                        Path.Combine(staging, "manifest.json"),
                        JsonSerializer.Serialize(
                            new BackupManifest(
                                FormatName,
                                FormatVersion,
                                createdAt,
                                HostVersion.Current,
                                Environment.Version.ToString()),
                            Json),
                        cancellationToken)
                    .ConfigureAwait(false);

                RestrictStagingTree(staging);
                stagingReady?.Invoke(staging);

                var archive = Path.Combine(_backupsDirectory, $"{backupId}.zip");
                ZipFile.CreateFromDirectory(
                    staging,
                    archive,
                    CompressionLevel.Optimal,
                    includeBaseDirectory: false);
                HostPermissions.RestrictFile(archive);
                return new HostBackupDto(backupId, createdAt, new FileInfo(archive).Length);
            }
            finally
            {
                TryDeleteDirectory(staging);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void CopyDatabase(
        string source,
        string destination,
        bool scrubConnectionTables = false,
        bool scrubDiagnosticOccurrences = false)
    {
        if (!File.Exists(source))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var from = Connect(source, SqliteOpenMode.ReadOnly);
        using var to = Connect(destination, SqliteOpenMode.ReadWriteCreate);
        from.BackupDatabase(to);
        if (scrubConnectionTables)
        {
            ScrubConnectionTables(to);
        }

        if (scrubDiagnosticOccurrences)
        {
            ScrubDiagnosticOccurrences(to);
        }
    }

    /// <summary>
    /// Operational occurrences carry local provider ids and failure history
    /// that must not travel in a host backup. Delete the copied rows and vacuum
    /// so old pages cannot carry them into the archive. Older databases without
    /// the table are left untouched. Restore does not import past diagnostics;
    /// the live host initializes and repopulates its own table.
    /// </summary>
    private static void ScrubDiagnosticOccurrences(SqliteConnection connection)
    {
        using var exists = connection.CreateCommand();
        exists.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name = 'diagnostic_occurrences'";
        if (Convert.ToInt64(exists.ExecuteScalar()) == 0)
        {
            return;
        }

        using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM diagnostic_occurrences";
        delete.ExecuteNonQuery();
        using var vacuum = connection.CreateCommand();
        vacuum.CommandText = "VACUUM";
        vacuum.ExecuteNonQuery();
    }

    /// <summary>
    /// Grants and connection metadata belong to this installation and must not
    /// travel in a host backup. Remove their rows and vacuum the copy so old
    /// pages cannot carry labels or ids into the archive.
    /// </summary>
    private static void ScrubConnectionTables(SqliteConnection connection)
    {
        var removed = false;
        foreach (var table in new[]
                 {
                     "project_connection_defaults",
                     "project_connection_grants",
                     "service_connections",
                 })
        {
            using var exists = connection.CreateCommand();
            exists.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
            exists.Parameters.AddWithValue("$name", table);
            if (Convert.ToInt64(exists.ExecuteScalar()) == 0)
            {
                continue;
            }

            using var delete = connection.CreateCommand();
            delete.CommandText = $"DELETE FROM {table}";
            delete.ExecuteNonQuery();
            removed = true;
        }

        if (removed)
        {
            using var vacuum = connection.CreateCommand();
            vacuum.CommandText = "VACUUM";
            vacuum.ExecuteNonQuery();
        }
    }

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        // No pooling: the destination file must be closed before it is zipped.
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = mode,
                Pooling = false,
            }.ToString());
        connection.Open();
        return connection;
    }

    private static void CopyDirectory(
        string source,
        string destination,
        IReadOnlySet<string>? excludedDirectoryNames = null)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(
                file,
                Path.Combine(destination, Path.GetFileName(file)),
                overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (excludedDirectoryNames?.Contains(name) == true)
            {
                continue;
            }

            CopyDirectory(
                directory,
                Path.Combine(destination, name),
                excludedDirectoryNames);
        }
    }

    private static void RestrictStagingTree(string root)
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

    private static string NewSuffix() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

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

    private sealed record BackupManifest(
        string Format,
        int Version,
        DateTimeOffset CreatedAt,
        string AppVersion,
        string DotnetVersion);
}
