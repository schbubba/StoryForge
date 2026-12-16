using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// Owns the artifact-family identity and the slot key migration shared by the
/// run, project, manifest and QA stores.
/// </summary>
public static class ArtifactSchema
{
    /// <summary>
    /// The family id of one step output. The workflow id scopes it, and a
    /// non-empty output slot adds a separate family for a binary output.
    /// </summary>
    public static string FamilyId(string workflowId, string stepId, string? slot = null)
    {
        var baseId = $"{workflowId}:{stepId}";
        if (string.IsNullOrEmpty(slot))
        {
            return ArtifactIds.Validate(baseId, nameof(stepId));
        }

        var candidate = $"{baseId}:{slot}";
        if (candidate.Length > ArtifactIds.MaxLength)
        {
            var suffix = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(slot)))
                .ToLowerInvariant()[..16];
            candidate = $"{baseId}:{suffix}";
        }

        return ArtifactIds.Validate(candidate, nameof(slot));
    }

    /// <summary>
    /// Gives older artifact tables a slot key so one step attempt can hold both
    /// its JSON result and several binary outputs. The project table is also
    /// rebuilt without the legacy episode and record columns. The tables are
    /// rebuilt because their keys or column sets change; pre-slot rows get the
    /// empty slot. Safe to call when either table is absent or already migrated.
    /// </summary>
    public static void EnsureSlotColumns(SqliteConnection connection)
    {
        if (TableExists(connection, "run_artifacts")
            && !HasColumn(connection, "run_artifacts", "slot"))
        {
            RebuildRunArtifacts(connection);
        }

        if (TableExists(connection, "project_artifacts")
            && ProjectArtifactsNeedRebuild(connection))
        {
            RebuildProjectArtifacts(connection);
        }
    }

    private static void RebuildRunArtifacts(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DROP TABLE IF EXISTS run_artifacts_slots;
            CREATE TABLE run_artifacts_slots (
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
                slot TEXT NOT NULL DEFAULT '',
                PRIMARY KEY (run_id, step_id, attempt, slot)
            );
            INSERT INTO run_artifacts_slots (
                run_id, step_id, attempt, artifact_id, media_type,
                relative_path, byte_length, source, created_at, project_id, slot)
            SELECT run_id, step_id, attempt, artifact_id, media_type,
                relative_path, byte_length, source, created_at, project_id, ''
            FROM run_artifacts;
            DROP TABLE run_artifacts;
            ALTER TABLE run_artifacts_slots RENAME TO run_artifacts;
            """;
        try
        {
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch (SqliteException)
        {
            // A second process can migrate first; refuse only when it is still absent.
            transaction.Rollback();
            if (!HasColumn(connection, "run_artifacts", "slot"))
            {
                throw;
            }
        }
    }

    private static void RebuildProjectArtifacts(SqliteConnection connection)
    {
        var slotValue = HasColumn(connection, "project_artifacts", "slot")
            ? "slot"
            : "''";
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DROP TABLE IF EXISTS project_artifacts_slots;
            CREATE TABLE project_artifacts_slots (
                project_id TEXT NOT NULL,
                artifact_id TEXT NOT NULL,
                version INTEGER NOT NULL,
                artifact_type TEXT NOT NULL,
                status TEXT NOT NULL,
                content_hash TEXT NULL,
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                slot TEXT NOT NULL DEFAULT '',
                PRIMARY KEY (project_id, artifact_id, version),
                UNIQUE (run_id, step_id, attempt, slot)
            );
            INSERT INTO project_artifacts_slots (
                project_id, artifact_id, version, artifact_type, status,
                content_hash, run_id, step_id, attempt, created_at, slot)
            SELECT project_id, artifact_id, version, artifact_type, status,
                content_hash, run_id, step_id, attempt, created_at, {slotValue}
            FROM project_artifacts;
            DROP TABLE project_artifacts;
            ALTER TABLE project_artifacts_slots RENAME TO project_artifacts;
            """;
        try
        {
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch (SqliteException)
        {
            // A second process can migrate first; refuse only when the old shape remains.
            transaction.Rollback();
            if (ProjectArtifactsNeedRebuild(connection))
            {
                throw;
            }
        }
    }

    private static bool ProjectArtifactsNeedRebuild(SqliteConnection connection) =>
        !HasColumn(connection, "project_artifacts", "slot")
        || HasColumn(connection, "project_artifacts", "episode_id")
        || HasColumn(connection, "project_artifacts", "record_id");

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    private static bool HasColumn(SqliteConnection connection, string table, string name)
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
}
