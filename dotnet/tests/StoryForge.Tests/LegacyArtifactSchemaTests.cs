using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>
/// Artifact tables created before the slot key must migrate no matter which
/// store opens the shared database first.
/// </summary>
public sealed class LegacyArtifactSchemaTests
{
    [Fact]
    public void ProjectStore_migrates_and_backfills_pre_slot_artifact_tables()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy", null);
            store.CreateRun("run_legacy", Package(), "{}", null, null, project.ProjectId);
            var bytes = """{"outline":"One"}"""u8.ToArray();
            var artifactId = Digest(bytes);
            store.AddArtifact(new WorkflowArtifactRecord(
                "run_legacy",
                "outline",
                1,
                artifactId,
                "application/json",
                $"projects/{project.ProjectId}/artifacts/{artifactId}.json",
                bytes.LongLength,
                "step:outline#1",
                DateTimeOffset.UtcNow));
            using (var clear = new SqliteConnection($"Data Source={database}"))
            {
                clear.Open();
                using var delete = clear.CreateCommand();
                delete.CommandText = "DELETE FROM project_artifacts;";
                delete.ExecuteNonQuery();
            }

            ConvertArtifactTablesToLegacy(database);

            SqliteConnection.ClearAllPools();
            _ = new ProjectStore(database);

            using var connection = new SqliteConnection($"Data Source={database}");
            connection.Open();
            Assert.True(HasColumn(connection, "run_artifacts", "slot"));
            Assert.True(HasColumn(connection, "project_artifacts", "slot"));
            using var run = connection.CreateCommand();
            run.CommandText = "SELECT slot FROM run_artifacts WHERE run_id = 'run_legacy';";
            Assert.Equal(string.Empty, run.ExecuteScalar());
            using var version = connection.CreateCommand();
            version.CommandText = """
                SELECT artifact_id, version, run_id, step_id, attempt, slot
                FROM project_artifacts WHERE project_id = $project;
                """;
            version.Parameters.AddWithValue("$project", project.ProjectId);
            using var reader = version.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("pkg:outline", reader.GetString(0));
            Assert.Equal(1, reader.GetInt32(1));
            Assert.Equal("run_legacy", reader.GetString(2));
            Assert.Equal("outline", reader.GetString(3));
            Assert.Equal(1, reader.GetInt32(4));
            Assert.Equal(string.Empty, reader.GetString(5));
            Assert.False(reader.Read());
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void QaStore_migrates_pre_slot_tables_before_the_run_store_opens()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy QA", null);
            store.CreateRun("run_qa", Package(), "{}", null, null, project.ProjectId);
            var bytes = """{"outline":"QA"}"""u8.ToArray();
            var artifactId = Digest(bytes);
            store.AddArtifact(new WorkflowArtifactRecord(
                "run_qa",
                "outline",
                1,
                artifactId,
                "application/json",
                $"projects/{project.ProjectId}/artifacts/{artifactId}.json",
                bytes.LongLength,
                "step:outline#1",
                DateTimeOffset.UtcNow));
            ConvertArtifactTablesToLegacy(database);

            SqliteConnection.ClearAllPools();
            var qa = new QaStore(database);
            var rows = qa.ListLatestProjectArtifactsWithDecisions(project.ProjectId);

            var row = Assert.Single(rows);
            Assert.Equal("pkg:outline", row.Artifact.ArtifactId);
            Assert.Equal("application/json", row.Artifact.MediaType);
            using var check = new SqliteConnection($"Data Source={database}");
            check.Open();
            Assert.True(HasColumn(check, "run_artifacts", "slot"));
            Assert.True(HasColumn(check, "project_artifacts", "slot"));
        }
        finally
        {
            Delete(root);
        }
    }

    private static void ConvertArtifactTablesToLegacy(string database)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TABLE IF EXISTS run_artifacts_legacy;
            CREATE TABLE run_artifacts_legacy (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                artifact_id TEXT NOT NULL,
                media_type TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                byte_length INTEGER NOT NULL,
                source TEXT NOT NULL,
                created_at TEXT NOT NULL,
                project_id TEXT NULL,
                PRIMARY KEY (run_id, step_id, attempt)
            );
            INSERT INTO run_artifacts_legacy (
                run_id, step_id, attempt, artifact_id, media_type,
                relative_path, byte_length, source, created_at, project_id)
            SELECT run_id, step_id, attempt, artifact_id, media_type,
                relative_path, byte_length, source, created_at, project_id
            FROM run_artifacts;
            DROP TABLE run_artifacts;
            ALTER TABLE run_artifacts_legacy RENAME TO run_artifacts;

            DROP TABLE IF EXISTS project_artifacts_legacy;
            CREATE TABLE project_artifacts_legacy (
                project_id TEXT NOT NULL,
                artifact_id TEXT NOT NULL,
                version INTEGER NOT NULL,
                artifact_type TEXT NOT NULL,
                status TEXT NOT NULL,
                episode_id TEXT NULL,
                content_hash TEXT NULL,
                record_id TEXT NULL,
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (project_id, artifact_id, version),
                UNIQUE (run_id, step_id, attempt)
            );
            INSERT INTO project_artifacts_legacy (
                project_id, artifact_id, version, artifact_type, status,
                episode_id, content_hash, record_id, run_id, step_id,
                attempt, created_at)
            SELECT project_id, artifact_id, version, artifact_type, status,
                episode_id, content_hash, record_id, run_id, step_id,
                attempt, created_at
            FROM project_artifacts;
            DROP TABLE project_artifacts;
            ALTER TABLE project_artifacts_legacy RENAME TO project_artifacts;
            """;
        command.ExecuteNonQuery();
    }

    private static bool HasColumn(
        SqliteConnection connection,
        string table,
        string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string Digest(byte[] bytes) =>
        Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();

    private static WorkflowPackage Package() => new(
        "/tmp/package",
        "schema",
        "pkg",
        "Package",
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
            $"storyforge-legacy-schema-{Guid.NewGuid():N}");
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
