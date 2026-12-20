using Microsoft.Data.Sqlite;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

/// <summary>
/// Writes and restores consistent copies of the audit database. A backup is
/// verified before and after restore; the live store keeps the write lock.
/// </summary>
internal static class AuditBackup
{
    public static void BackupTo(AuditStore store, string backupPath)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var destination = Path.GetFullPath(backupPath);
        if (SamePath(destination, store.DatabasePath))
        {
            throw new InvalidOperationException(
                "The audit backup path must differ from the live audit database.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        DeleteDatabaseFiles(temporary);
        try
        {
            lock (store.SyncRoot)
            {
                using var source = store.Open();
                using var targetConnection = new SqliteConnection(
                    new SqliteConnectionStringBuilder
                    {
                        DataSource = temporary,
                        Pooling = false,
                    }.ToString());
                targetConnection.Open();
                source.BackupDatabase(targetConnection);
            }

            HostPermissions.RestrictFile(temporary);
            DeleteDatabaseFiles(destination);
            File.Move(temporary, destination, overwrite: true);
            HostPermissions.RestrictFile(destination);
        }
        finally
        {
            DeleteDatabaseFiles(temporary);
        }
    }

    public static void RestoreFrom(string backupPath, string databasePath, bool force)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var sourcePath = Path.GetFullPath(backupPath);
        var destination = Path.GetFullPath(databasePath);
        if (SamePath(sourcePath, destination))
        {
            throw new ArgumentException(
                "The audit backup path must differ from the restore destination.",
                nameof(backupPath));
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The audit backup was not found.", sourcePath);
        }

        if (File.Exists(destination) && !force)
        {
            throw new IOException(
                "The audit database already exists. Pass --force to replace it.");
        }

        using (var source = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
        {
            source.Open();
            var report = AuditIntegrityVerifier.VerifyConnection(source);
            if (!report.Valid)
            {
                throw new InvalidDataException(
                    $"The audit backup failed integrity verification: {report.Failure}");
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        DeleteDatabaseFiles(destination);

        using (var source = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
        {
            source.Open();
            using var target = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = destination,
                    Pooling = false,
                }.ToString());
            target.Open();
            source.BackupDatabase(target);
        }

        HostPermissions.RestrictFile(destination);
        var restored = new AuditStore(destination);
        var after = restored.VerifyIntegrity();
        if (!after.Valid)
        {
            DeleteDatabaseFiles(destination);
            throw new InvalidDataException(
                $"The restored audit database failed integrity verification: {after.Failure}");
        }
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    private static void DeleteDatabaseFiles(string path)
    {
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }
}
