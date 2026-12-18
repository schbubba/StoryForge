using System.IO.Compression;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Settings;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Host backup scrubs diagnostic occurrences; logs and runtime DB stay out.</summary>
public sealed class HostBackupDiagnosticsTests
{
    [Fact]
    public async Task Host_backup_scrubs_occurrences_and_vacuums_the_copied_database()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "runs.db");
        var store = new WorkflowRunStore(database);
        var diagnosticEvent = DiagnosticFactory.CreateEvent(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Host,
            DiagnosticSourceBoundary.HostApi,
            "api.request",
            "backup secret message",
            code: "host.unhandled-exception",
            traceId: "trace-backup",
            runId: "run-backup");
        store.InsertDiagnosticOccurrence(diagnosticEvent.ToOccurrence());
        Assert.Equal(1, store.CountDiagnosticOccurrencesSince(
            DateTimeOffset.UtcNow.AddHours(-1)));
        await File.WriteAllTextAsync(
            Path.Combine(data.Path, "auth.log"),
            "audit line\n");
        Directory.CreateDirectory(Path.Combine(data.Path, "logs"));
        await File.WriteAllTextAsync(
            Path.Combine(data.Path, "logs", "host-20261218.jsonl"),
            "{}\n");
        await File.WriteAllTextAsync(
            Path.Combine(data.Path, "inference.db"),
            "not included");
        Directory.CreateDirectory(Path.Combine(data.Path, "diagnostics"));
        await File.WriteAllTextAsync(
            Path.Combine(data.Path, "diagnostics", "diag-old.json"),
            "{}");

        var backup = await new HostBackupService(data.Path).CreateAsync();
        var archivePath = Path.Combine(data.Path, "backups", backup.BackupId + ".zip");
        using var archive = ZipFile.OpenRead(archivePath);
        Assert.DoesNotContain(
            archive.Entries,
            entry => entry.FullName.StartsWith("logs/", StringComparison.Ordinal));
        Assert.DoesNotContain(
            archive.Entries,
            entry => entry.FullName.StartsWith("diagnostics/", StringComparison.Ordinal));
        Assert.DoesNotContain(
            archive.Entries,
            entry => entry.FullName.Equals("auth.log", StringComparison.Ordinal));
        Assert.DoesNotContain(
            archive.Entries,
            entry => entry.FullName.Equals("inference.db", StringComparison.Ordinal));

        var extracted = Path.Combine(data.Path, "extracted-runs.db");
        archive.GetEntry("runs.db")!.ExtractToFile(extracted);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = extracted,
                       Mode = SqliteOpenMode.ReadOnly,
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM diagnostic_occurrences;";
            Assert.Equal(0L, Convert.ToInt64(count.ExecuteScalar()));
        }

        // The live store keeps its history; only the copied database is scrubbed.
        Assert.Equal(
            1,
            store.CountDiagnosticOccurrencesSince(DateTimeOffset.UtcNow.AddHours(-1)));
    }

    [Fact]
    public async Task Host_backup_copies_a_database_without_the_occurrence_table()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "runs.db");
        using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE runs (run_id TEXT PRIMARY KEY, status TEXT NOT NULL);";
            command.ExecuteNonQuery();
        }

        var backup = await new HostBackupService(data.Path).CreateAsync();
        var archivePath = Path.Combine(data.Path, "backups", backup.BackupId + ".zip");
        using var archive = ZipFile.OpenRead(archivePath);
        var extracted = Path.Combine(data.Path, "extracted-old-runs.db");
        archive.GetEntry("runs.db")!.ExtractToFile(extracted);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = extracted,
                       Mode = SqliteOpenMode.ReadOnly,
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var exists = connection.CreateCommand();
            exists.CommandText =
                "SELECT COUNT(*) FROM sqlite_master "
                + "WHERE type = 'table' AND name = 'diagnostic_occurrences';";
            Assert.Equal(0L, Convert.ToInt64(exists.ExecuteScalar()));
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-backup-diagnostics-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
