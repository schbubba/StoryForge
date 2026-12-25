using System.Text;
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
    private static readonly string[] CanonicalProjectArtifactColumns =
    [
        "project_id",
        "organization_id",
        "artifact_id",
        "version",
        "artifact_type",
        "status",
        "content_hash",
        "run_id",
        "step_id",
        "attempt",
        "created_at",
        "slot",
        "producer_kind",
        "report_generation_id",
        "media_type",
        "byte_length",
        "relative_path",
        "file_name",
    ];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ProjectStore_migrates_pre_slot_artifact_tables(
        bool hasEpisode,
        bool hasRecord)
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy", null);
            var hash = AddArtifact(
                store,
                project.ProjectId,
                "run_legacy",
                "outline",
                1,
                """{"outline":"One"}""");
            ConvertArtifactTablesToPreSlot(database, hasEpisode, hasRecord);

            SqliteConnection.ClearAllPools();
            _ = new ProjectStore(database);

            var row = Assert.Single(ReadProjectArtifacts(database, project.ProjectId));
            Assert.Equal("pkg:outline", row.ArtifactId);
            Assert.Equal(1, row.Version);
            Assert.Equal("run_legacy", row.RunId);
            Assert.Equal("outline", row.StepId);
            Assert.Equal(1, row.Attempt);
            Assert.Equal(hash, row.ContentHash);
            Assert.Equal(string.Empty, row.Slot);

            // Reopening an already migrated database changes nothing.
            SqliteConnection.ClearAllPools();
            _ = new ProjectStore(database);
            Assert.Single(ReadProjectArtifacts(database, project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ProjectStore_migrates_current_slot_table_with_legacy_columns(
        bool hasEpisode,
        bool hasRecord)
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy slots", null);
            var hash = AddArtifact(
                store,
                project.ProjectId,
                "run_slots",
                "render",
                1,
                """{"outline":"One"}""");
            var videoHash = AddArtifact(
                store,
                project.ProjectId,
                "run_slots",
                "render",
                1,
                """{"video":"Clip"}""",
                "video");
            ConvertProjectArtifactsToCurrentSlotWithLegacyColumns(
                database,
                hasEpisode,
                hasRecord);

            SqliteConnection.ClearAllPools();
            _ = new ProjectStore(database);

            var rows = ReadProjectArtifacts(database, project.ProjectId);
            Assert.Equal(2, rows.Count);
            Assert.Equal("pkg:render", rows[0].ArtifactId);
            Assert.Equal(string.Empty, rows[0].Slot);
            Assert.Equal(hash, rows[0].ContentHash);
            Assert.Equal("pkg:render:video", rows[1].ArtifactId);
            Assert.Equal("video", rows[1].Slot);
            Assert.Equal(videoHash, rows[1].ContentHash);

            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                Assert.Equal(2, UniqueIndexCount(connection, "project_artifacts"));
            }

            SqliteConnection.ClearAllPools();
            _ = new ProjectStore(database);
            var reopened = ReadProjectArtifacts(database, project.ProjectId);
            Assert.Equal(2, reopened.Count);
            Assert.Equal("video", reopened[1].Slot);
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
            var hash = AddArtifact(
                store,
                project.ProjectId,
                "run_qa",
                "outline",
                1,
                """{"outline":"QA"}""");
            ConvertArtifactTablesToPreSlot(database, hasEpisode: true, hasRecord: true);

            SqliteConnection.ClearAllPools();
            var qa = new QaStore(database);
            var rows = qa.ListLatestProjectArtifactsWithDecisions(project.ProjectId);

            var row = Assert.Single(rows);
            Assert.Equal("pkg:outline", row.Artifact.ArtifactId);
            Assert.Equal("application/json", row.Artifact.MediaType);
            Assert.Equal(hash, row.Artifact.ContentHash);
            Assert.Null(row.Decision);
            Assert.Single(ReadProjectArtifacts(database, project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void WorkflowRunStore_migrates_pre_slot_tables_before_other_stores_open()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy run store", null);
            var hash = AddArtifact(
                store,
                project.ProjectId,
                "run_first",
                "outline",
                1,
                """{"outline":"First"}""");
            ConvertArtifactTablesToPreSlot(database, hasEpisode: false, hasRecord: false);

            SqliteConnection.ClearAllPools();
            var migrated = new WorkflowRunStore(database);
            var artifacts = migrated.ListProjectArtifacts(project.ProjectId, 200, 0);

            var artifact = Assert.Single(artifacts);
            Assert.Equal("pkg:outline", artifact.ArtifactId);
            Assert.Equal(hash, artifact.ContentHash);
            Assert.Single(ReadProjectArtifacts(database, project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Fresh_database_creates_canonical_project_artifacts_table()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            _ = new WorkflowRunStore(database);
            _ = new ProjectStore(database);

            using var connection = new SqliteConnection($"Data Source={database}");
            connection.Open();
            AssertCanonicalColumns(connection);
            Assert.False(TableExists(connection, "project_locations"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void ProjectStore_drops_legacy_project_locations_and_keeps_project_data()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy locations", null);
            var hash = AddArtifact(
                store,
                project.ProjectId,
                "run_locations",
                "outline",
                1,
                """{"outline":"Kept"}""");
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE project_locations (
                        project_id TEXT NOT NULL,
                        location_id TEXT NOT NULL,
                        name TEXT NOT NULL,
                        description TEXT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        PRIMARY KEY (project_id, location_id)
                    );
                    INSERT INTO project_locations (
                        project_id, location_id, name, description,
                        created_at, updated_at)
                    VALUES (
                        $project, 'location_old', 'Old place', NULL,
                        '2026-12-01T00:00:00.0000000+00:00',
                        '2026-12-01T00:00:00.0000000+00:00');
                    """;
                command.Parameters.AddWithValue("$project", project.ProjectId);
                command.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            var reopened = new ProjectStore(database);

            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                Assert.False(TableExists(connection, "project_locations"));
            }

            Assert.NotNull(reopened.Get(project.ProjectId));
            Assert.NotNull(new WorkflowRunStore(database).GetRun("run_locations"));
            var artifact = Assert.Single(ReadProjectArtifacts(database, project.ProjectId));
            Assert.Equal(hash, artifact.ContentHash);
        }
        finally
        {
            Delete(root);
        }
    }

    private static string AddArtifact(
        WorkflowRunStore store,
        string projectId,
        string runId,
        string stepId,
        int attempt,
        string content,
        string slot = "")
    {
        if (store.GetRun(runId) is null)
        {
            store.CreateRun(runId, Package(), "{}", null, null, projectId);
        }

        var bytes = Encoding.UTF8.GetBytes(content);
        var artifactId = Digest(bytes);
        store.AddArtifact(new WorkflowArtifactRecord(
            runId,
            stepId,
            attempt,
            artifactId,
            "application/json",
            $"projects/{projectId}/artifacts/{artifactId}.json",
            bytes.LongLength,
            $"step:{stepId}#{attempt}",
            DateTimeOffset.UtcNow,
            slot));
        return artifactId;
    }

    private static IReadOnlyList<ArtifactRow> ReadProjectArtifacts(
        string database,
        string projectId)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        AssertCanonicalColumns(connection);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT artifact_id, version, run_id, step_id, attempt, content_hash, slot
            FROM project_artifacts
            WHERE project_id = $project
            ORDER BY artifact_id, version;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var rows = new List<ArtifactRow>();
        while (reader.Read())
        {
            rows.Add(new ArtifactRow(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6)));
        }

        return rows;
    }

    private static void ConvertArtifactTablesToPreSlot(
        string database,
        bool hasEpisode,
        bool hasRecord)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using (var command = connection.CreateCommand())
        {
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
                """;
            command.ExecuteNonQuery();
        }

        ConvertProjectArtifacts(
            connection,
            preSlot: true,
            hasEpisode,
            hasRecord);
    }

    private static void ConvertProjectArtifactsToCurrentSlotWithLegacyColumns(
        string database,
        bool hasEpisode,
        bool hasRecord)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        ConvertProjectArtifacts(
            connection,
            preSlot: false,
            hasEpisode,
            hasRecord);
    }

    private static void ConvertProjectArtifacts(
        SqliteConnection connection,
        bool preSlot,
        bool hasEpisode,
        bool hasRecord)
    {
        var columnDefs = new List<string>();
        var names = new List<string>();
        var values = new List<string>();
        AddColumn("project_id", "project_id TEXT NOT NULL", "project_id");
        AddColumn("artifact_id", "artifact_id TEXT NOT NULL", "artifact_id");
        AddColumn("version", "version INTEGER NOT NULL", "version");
        AddColumn("artifact_type", "artifact_type TEXT NOT NULL", "artifact_type");
        AddColumn("status", "status TEXT NOT NULL", "status");
        if (hasEpisode)
        {
            AddColumn("episode_id", "episode_id TEXT NULL", "'episode_legacy'");
        }

        AddColumn("content_hash", "content_hash TEXT NULL", "content_hash");
        if (hasRecord)
        {
            AddColumn("record_id", "record_id TEXT NULL", "'record_legacy'");
        }

        AddColumn("run_id", "run_id TEXT NOT NULL", "run_id");
        AddColumn("step_id", "step_id TEXT NOT NULL", "step_id");
        AddColumn("attempt", "attempt INTEGER NOT NULL", "attempt");
        AddColumn("created_at", "created_at TEXT NOT NULL", "created_at");
        if (!preSlot)
        {
            AddColumn("slot", "slot TEXT NOT NULL DEFAULT ''", "slot");
        }

        var constraints = new List<string>
        {
            "PRIMARY KEY (project_id, artifact_id, version)",
            preSlot
                ? "UNIQUE (run_id, step_id, attempt)"
                : "UNIQUE (run_id, step_id, attempt, slot)",
        };
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP TABLE IF EXISTS project_artifacts_legacy;
            CREATE TABLE project_artifacts_legacy (
                {string.Join(",\n    ", columnDefs)},
                {string.Join(",\n    ", constraints)}
            );
            INSERT INTO project_artifacts_legacy (
                {string.Join(", ", names)}
            )
            SELECT {string.Join(", ", values)}
            FROM project_artifacts;
            DROP TABLE project_artifacts;
            ALTER TABLE project_artifacts_legacy RENAME TO project_artifacts;
            """;
        command.ExecuteNonQuery();

        void AddColumn(string name, string definition, string value)
        {
            names.Add(name);
            columnDefs.Add(definition);
            values.Add(value);
        }
    }

    private static void AssertCanonicalColumns(SqliteConnection connection)
    {
        Assert.Equal(CanonicalProjectArtifactColumns, ColumnNames(connection, "project_artifacts"));
        Assert.True(HasColumn(connection, "run_artifacts", "slot"));
    }

    private static string[] ColumnNames(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(1));
        }

        return names.ToArray();
    }

    private static int UniqueIndexCount(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA index_list({table});";
        using var reader = command.ExecuteReader();
        var count = 0;
        while (reader.Read())
        {
            if (reader.GetInt32(2) == 1)
            {
                count++;
            }
        }

        return count;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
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

    private sealed record ArtifactRow(
        string ArtifactId,
        int Version,
        string RunId,
        string StepId,
        int Attempt,
        string? ContentHash,
        string Slot);
}
