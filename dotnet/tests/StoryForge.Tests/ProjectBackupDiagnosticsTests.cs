using System.IO.Compression;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Project backups exclude diagnostic occurrences and restore leaves the live
/// diagnostics table untouched.
/// </summary>
public sealed class ProjectBackupDiagnosticsTests
{
    [Fact]
    public void Project_backup_excludes_occurrences_and_restore_keeps_live_rows()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "source", "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Backup diagnostics", null);
            store.CreateRun(
                "run_backup",
                Package(),
                "{}",
                null,
                null,
                project.ProjectId);
            var sourceOccurrence = Occurrence(
                project.ProjectId,
                "run_backup",
                "occ_host_source");
            store.InsertDiagnosticOccurrence(sourceOccurrence);
            Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);

            var archive = Path.Combine(root, "project.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);

            var extracted = Path.Combine(root, "extracted-project.db");
            ExtractEntry(archive, "project.db", extracted);
            using (var connection = new SqliteConnection($"Data Source={extracted}"))
            {
                connection.Open();
                Assert.False(TableExists(connection, "diagnostic_occurrences"));
            }

            var restoredDatabase = Path.Combine(root, "restored", "runs.db");
            var restoredStore = new WorkflowRunStore(restoredDatabase);
            _ = new ProjectStore(restoredDatabase);
            var liveOccurrence = Occurrence(
                project.ProjectId,
                "run_live",
                "occ_host_live");
            restoredStore.InsertDiagnosticOccurrence(liveOccurrence);

            ProjectBackup.Restore(restoredDatabase, archive);

            var stored = Assert.Single(restoredStore.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal(liveOccurrence.OccurrenceId, stored.OccurrenceId);
            Assert.Equal("run_live", stored.RunId);
            Assert.NotEqual(sourceOccurrence.OccurrenceId, stored.OccurrenceId);
            Assert.NotNull(restoredStore.GetRun("run_backup"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Project_backup_works_when_the_source_has_no_diagnostics_table()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "old", "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Old host", null);
            store.CreateRun("run_old", Package(), "{}", null, null, project.ProjectId);
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var drop = connection.CreateCommand();
                drop.CommandText = "DROP TABLE diagnostic_occurrences;";
                drop.ExecuteNonQuery();
            }

            var archive = Path.Combine(root, "old-project.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);

            var restoredDatabase = Path.Combine(root, "restored-old", "runs.db");
            var restoredStore = new WorkflowRunStore(restoredDatabase);
            _ = new ProjectStore(restoredDatabase);
            ProjectBackup.Restore(restoredDatabase, archive);

            using (var connection = new SqliteConnection($"Data Source={restoredDatabase}"))
            {
                connection.Open();
                Assert.True(TableExists(connection, "diagnostic_occurrences"));
            }

            Assert.Empty(restoredStore.QueryDiagnosticOccurrences(new()).Items);
            Assert.NotNull(restoredStore.GetRun("run_old"));
        }
        finally
        {
            Delete(root);
        }
    }

    private static ErrorOccurrence Occurrence(
        string projectId,
        string runId,
        string occurrenceId) =>
        DiagnosticFactory.CreateEvent(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Workflow,
            DiagnosticSourceBoundary.HostConductor,
            "run.execute",
            "A project run failed.",
            code: "workflow.step-failed",
            occurrenceId: occurrenceId,
            runId: runId,
            projectId: projectId,
            retryable: false).ToOccurrence();

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    private static void ExtractEntry(string archivePath, string entryName, string destination)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entry = archive.GetEntry(entryName)
            ?? throw new InvalidOperationException($"Archive has no '{entryName}' entry.");
        entry.ExtractToFile(destination, overwrite: true);
    }

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "backup-diagnostics-test",
        "Backup diagnostics test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-project-backup-diagnostics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
