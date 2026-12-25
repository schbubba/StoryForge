using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// Owns the artifact-family identity and the artifact table migrations shared
/// by the run, project, manifest and QA stores.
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
    /// Gives older artifact tables the slot key and explicit producer/owner
    /// metadata. The project table is rebuilt because its key and column set
    /// change; pre-slot rows get the empty slot and all existing rows become
    /// workflow-step, project-owned rows. Safe to call when either table is
    /// absent or already migrated.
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

        if (TableExists(connection, "project_artifacts"))
        {
            EnsureArtifactIndexes(connection);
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
        var hasSlot = HasColumn(connection, "project_artifacts", "slot");
        var slotValue = hasSlot ? "slot" : "''";
        var slotRef = hasSlot ? "project_artifacts.slot" : "''";
        var hasRunArtifacts = TableExists(connection, "run_artifacts");
        var organizationValue = HasColumn(connection, "project_artifacts", "organization_id")
            ? "organization_id"
            : "NULL";
        var producerValue = HasColumn(connection, "project_artifacts", "producer_kind")
            ? "producer_kind"
            : "CASE WHEN project_id IS NOT NULL THEN 'workflow_step' ELSE 'report_generation' END";
        var reportGenerationValue = HasColumn(
            connection,
            "project_artifacts",
            "report_generation_id")
            ? "report_generation_id"
            : "NULL";
        var fileValue = HasColumn(connection, "project_artifacts", "file_name")
            ? "file_name"
            : "NULL";
        string RunValue(string column, string fallback)
        {
            if (HasColumn(connection, "project_artifacts", column))
            {
                return $"COALESCE({column}, {fallback})";
            }

            if (!hasRunArtifacts)
            {
                return fallback;
            }

            return $"""
                COALESCE((
                    SELECT r.{column} FROM run_artifacts r
                    WHERE r.run_id = project_artifacts.run_id
                      AND r.step_id = project_artifacts.step_id
                      AND r.attempt = project_artifacts.attempt
                      AND r.slot = {slotRef}
                ), {fallback})
                """;
        }

        var mediaValue = RunValue("media_type", "'application/octet-stream'");
        var byteValue = RunValue("byte_length", "0");
        var pathValue = RunValue("relative_path", "''");
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DROP TABLE IF EXISTS project_artifacts_owner;
            {CreateProjectArtifactsSql("project_artifacts_owner")}
            INSERT INTO project_artifacts_owner (
                project_id, organization_id, artifact_id, version, artifact_type,
                status, content_hash, run_id, step_id, attempt, created_at, slot,
                producer_kind, report_generation_id, media_type, byte_length,
                relative_path, file_name)
            SELECT project_id, {organizationValue}, artifact_id, version,
                artifact_type, status, content_hash, run_id, step_id, attempt,
                created_at, {slotValue}, {producerValue},
                {reportGenerationValue}, {mediaValue}, {byteValue}, {pathValue},
                {fileValue}
            FROM project_artifacts;
            DROP TABLE project_artifacts;
            ALTER TABLE project_artifacts_owner RENAME TO project_artifacts;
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

    private static string CreateProjectArtifactsSql(string table) => $"""
        CREATE TABLE {table} (
            project_id TEXT NULL,
            organization_id TEXT NULL,
            artifact_id TEXT NOT NULL,
            version INTEGER NOT NULL,
            artifact_type TEXT NOT NULL,
            status TEXT NOT NULL,
            content_hash TEXT NULL,
            run_id TEXT NULL,
            step_id TEXT NULL,
            attempt INTEGER NULL,
            created_at TEXT NOT NULL,
            slot TEXT NOT NULL DEFAULT '',
            producer_kind TEXT NOT NULL DEFAULT 'workflow_step'
                CHECK (producer_kind IN ('workflow_step', 'upload', 'report_generation')),
            report_generation_id TEXT NULL,
            media_type TEXT NOT NULL DEFAULT 'application/octet-stream',
            byte_length INTEGER NOT NULL DEFAULT 0,
            relative_path TEXT NOT NULL DEFAULT '',
            file_name TEXT NULL,
            UNIQUE (run_id, step_id, attempt, slot),
            CHECK (
                (project_id IS NOT NULL AND organization_id IS NULL)
                OR (project_id IS NULL AND organization_id IS NOT NULL)),
            CHECK (
                (producer_kind <> 'report_generation'
                    AND report_generation_id IS NULL)
                OR (producer_kind = 'report_generation'
                    AND report_generation_id IS NOT NULL
                    AND length(report_generation_id) > 0
                    AND run_id IS NULL AND step_id IS NULL AND attempt IS NULL)),
            CHECK (
                producer_kind <> 'workflow_step'
                OR (run_id IS NOT NULL AND step_id IS NOT NULL AND attempt IS NOT NULL))
        );
        """;

    private static void EnsureArtifactIndexes(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE UNIQUE INDEX IF NOT EXISTS project_artifacts_owner_version
                ON project_artifacts (
                    CASE WHEN project_id IS NOT NULL
                        THEN 'project:' || project_id
                        ELSE 'organization:' || organization_id END,
                    artifact_id,
                    version);
            CREATE INDEX IF NOT EXISTS project_artifacts_project_family
                ON project_artifacts (project_id, artifact_id, version);
            CREATE INDEX IF NOT EXISTS project_artifacts_organization_family
                ON project_artifacts (organization_id, artifact_id, version);
            """;
        command.ExecuteNonQuery();
    }

    private static bool ProjectArtifactsNeedRebuild(SqliteConnection connection) =>
        !HasColumn(connection, "project_artifacts", "slot")
        || !HasColumn(connection, "project_artifacts", "organization_id")
        || !HasColumn(connection, "project_artifacts", "producer_kind")
        || !HasColumn(connection, "project_artifacts", "report_generation_id")
        || !HasColumn(connection, "project_artifacts", "media_type")
        || !HasColumn(connection, "project_artifacts", "byte_length")
        || !HasColumn(connection, "project_artifacts", "relative_path")
        || !HasColumn(connection, "project_artifacts", "file_name")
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
