using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// Revision requests and their decisions. A revision stores the complete
/// replacement as a new project artifact version, linked to its source, and
/// records which version is active for the family.
/// </summary>
public partial class WorkflowRunStore
{
    /// <summary>Creates the revision and active-version tables when they are absent.</summary>
    private static void CreateRevisionTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS artifact_revisions (
                revision_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                artifact_id TEXT NOT NULL,
                source_version INTEGER NOT NULL,
                result_version INTEGER NOT NULL,
                instruction TEXT NOT NULL,
                actor TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL,
                decided_at TEXT NULL,
                decided_by TEXT NULL,
                previous_version INTEGER NULL
            );
            CREATE TABLE IF NOT EXISTS artifact_active_versions (
                project_id TEXT NOT NULL,
                artifact_id TEXT NOT NULL,
                version INTEGER NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (project_id, artifact_id)
            );
            """;
        command.ExecuteNonQuery();

        // A database written before the active table existed still knows its
        // approvals through the decision rows. Fill the newest approved version
        // of every family once, and never overwrite an active version.
        using var backfill = connection.CreateCommand();
        backfill.CommandText = """
            INSERT INTO artifact_active_versions (project_id, artifact_id, version, updated_at)
            SELECT d.project_id, d.artifact_id, d.version, d.decided_at
            FROM artifact_decisions d
            WHERE d.decision = 'approved'
              AND d.version = (
                  SELECT MAX(newer.version) FROM artifact_decisions newer
                  WHERE newer.project_id = d.project_id
                    AND newer.artifact_id = d.artifact_id
                    AND newer.decision = 'approved')
            ON CONFLICT (project_id, artifact_id) DO NOTHING;
            """;
        backfill.ExecuteNonQuery();
    }

    /// <summary>
    /// Stores one revision and its replacement version in one transaction. The
    /// replacement names the revision as its producer, links to the source
    /// version and starts as a draft.
    /// </summary>
    public ProjectArtifactRecord AddArtifactRevision(
        string revisionId,
        string projectId,
        string artifactId,
        int sourceVersion,
        string instruction,
        string actor,
        string mediaType,
        string relativePath,
        long byteLength,
        string contentHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revisionId);
        ArgumentNullException.ThrowIfNull(instruction);

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var version = NextArtifactVersion(connection, transaction, projectId, artifactId);
        var now = DateTimeOffset.UtcNow;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO project_artifacts (
                    project_id, artifact_id, version, artifact_type, status,
                    content_hash, run_id, step_id, attempt, created_at,
                    producer_kind, media_type, byte_length, relative_path)
                VALUES ($project, $artifact, $version, 'revision', $status,
                    $hash, $run, 'revision', 1, $now,
                    'workflow_step', $media, $bytes, $path);
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$artifact", artifactId);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$status", ArtifactStatus.Draft);
            command.Parameters.AddWithValue("$hash", contentHash);
            command.Parameters.AddWithValue("$run", revisionId);
            command.Parameters.AddWithValue("$now", Timestamp(now));
            command.Parameters.AddWithValue("$media", mediaType);
            command.Parameters.AddWithValue("$bytes", byteLength);
            command.Parameters.AddWithValue("$path", relativePath);
            command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO run_artifacts (
                    run_id, step_id, attempt, artifact_id, media_type, relative_path,
                    byte_length, source, created_at, project_id)
                VALUES ($run, 'revision', 1, $artifact, $media, $path, $bytes,
                    $source, $now, $project);
                """;
            command.Parameters.AddWithValue("$run", revisionId);
            command.Parameters.AddWithValue("$artifact", contentHash);
            command.Parameters.AddWithValue("$media", mediaType);
            command.Parameters.AddWithValue("$path", relativePath);
            command.Parameters.AddWithValue("$bytes", byteLength);
            command.Parameters.AddWithValue("$source", $"revision:{revisionId}");
            command.Parameters.AddWithValue("$now", Timestamp(now));
            command.Parameters.AddWithValue("$project", projectId);
            command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO project_artifact_edges (
                    project_id, child_artifact_id, child_version,
                    parent_artifact_id, parent_version, role)
                VALUES ($project, $child, $childVersion, $parent, $parentVersion, $role);
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$child", artifactId);
            command.Parameters.AddWithValue("$childVersion", version);
            command.Parameters.AddWithValue("$parent", artifactId);
            command.Parameters.AddWithValue("$parentVersion", sourceVersion);
            command.Parameters.AddWithValue("$role", ArtifactEdgeRole.Primary);
            command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO artifact_revisions (
                    revision_id, project_id, artifact_id, source_version,
                    result_version, instruction, actor, status, created_at)
                VALUES ($id, $project, $artifact, $sourceVersion, $resultVersion,
                    $instruction, $actor, $status, $now);
                """;
            command.Parameters.AddWithValue("$id", revisionId);
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$artifact", artifactId);
            command.Parameters.AddWithValue("$sourceVersion", sourceVersion);
            command.Parameters.AddWithValue("$resultVersion", version);
            command.Parameters.AddWithValue("$instruction", instruction);
            command.Parameters.AddWithValue("$actor", actor);
            command.Parameters.AddWithValue("$status", ArtifactRevisionStatuses.Requested);
            command.Parameters.AddWithValue("$now", Timestamp(now));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return GetProjectArtifact(projectId, artifactId, version)
            ?? throw new InvalidOperationException("The revision version was not stored.");
    }

    /// <summary>One revision, or null.</summary>
    public ArtifactRevisionRecord? GetArtifactRevision(string revisionId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"{RevisionSelect} WHERE revision_id = $id;";
        command.Parameters.AddWithValue("$id", revisionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRevision(reader) : null;
    }

    /// <summary>Revision requests for a project, newest first.</summary>
    public IReadOnlyList<ArtifactRevisionRecord> ListArtifactRevisions(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"{RevisionSelect} WHERE project_id = $project ORDER BY created_at DESC, revision_id DESC;";
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var revisions = new List<ArtifactRevisionRecord>();
        while (reader.Read())
        {
            revisions.Add(ReadRevision(reader));
        }

        return revisions;
    }

    /// <summary>The version that is active for one artifact family, or null.</summary>
    public int? GetActiveArtifactVersion(string projectId, string artifactId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT version FROM artifact_active_versions
            WHERE project_id = $project AND artifact_id = $artifact;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        return command.ExecuteScalar() is { } value
            ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>
    /// Accepts one requested revision: approves the result, supersedes the
    /// source, and makes the result the active version. The version that was
    /// active before is kept for rollback.
    /// </summary>
    public (ArtifactRevisionRecord Record, bool Conflict) AcceptArtifactRevision(
        string revisionId,
        string actor,
        string? note)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var revision = GetArtifactRevision(connection, transaction, revisionId);
        if (revision is null)
        {
            transaction.Rollback();
            return (null!, true);
        }

        if (!string.Equals(
                revision.Status,
                ArtifactRevisionStatuses.Requested,
                StringComparison.Ordinal))
        {
            transaction.Rollback();
            return (revision, true);
        }

        var previous = ReadActiveVersion(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId);
        if (previous == revision.ResultVersion)
        {
            // The result was approved before its revision was accepted, so it
            // cannot be its own rollback target.
            previous = null;
        }
        if (previous is null
            && string.Equals(
                GetArtifactDecision(
                    connection,
                    transaction,
                    revision.ProjectId,
                    revision.ArtifactId,
                    revision.SourceVersion)?.Decision,
                "approved",
                StringComparison.Ordinal))
        {
            previous = revision.SourceVersion;
        }

        WriteDecision(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.ResultVersion,
            "approved",
            note,
            actor);
        SetStatus(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.ResultVersion,
            ArtifactStatus.Approved);
        SetStatus(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.SourceVersion,
            ArtifactStatus.Superseded);
        SetActiveVersion(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.ResultVersion);
        if (!UpdateRevision(
            connection,
            transaction,
            revisionId,
            ArtifactRevisionStatuses.Requested,
            ArtifactRevisionStatuses.Accepted,
            actor,
            previous))
        {
            transaction.Rollback();
            return (GetArtifactRevision(revisionId)!, true);
        }

        transaction.Commit();
        return (GetArtifactRevision(revisionId)!, false);
    }

    /// <summary>
    /// Rejects one requested revision. The replacement is rejected and the
    /// active version does not move.
    /// </summary>
    public (ArtifactRevisionRecord Record, bool Conflict) RejectArtifactRevision(
        string revisionId,
        string actor,
        string? note)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var revision = GetArtifactRevision(connection, transaction, revisionId);
        if (revision is null)
        {
            transaction.Rollback();
            return (null!, true);
        }

        if (!string.Equals(
                revision.Status,
                ArtifactRevisionStatuses.Requested,
                StringComparison.Ordinal))
        {
            transaction.Rollback();
            return (revision, true);
        }

        WriteDecision(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.ResultVersion,
            "rejected",
            note,
            actor);
        SetStatus(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.ResultVersion,
            ArtifactStatus.Rejected);
        if (!UpdateRevision(
            connection,
            transaction,
            revisionId,
            ArtifactRevisionStatuses.Requested,
            ArtifactRevisionStatuses.Rejected,
            actor,
            previous: null))
        {
            transaction.Rollback();
            return (GetArtifactRevision(revisionId)!, true);
        }

        transaction.Commit();
        return (GetArtifactRevision(revisionId)!, false);
    }

    /// <summary>
    /// Rolls back one accepted revision to the version that was active before
    /// it. A revision with no earlier active version reports a conflict.
    /// </summary>
    public (ArtifactRevisionRecord Record, bool Conflict) RollbackArtifactRevision(
        string revisionId,
        string actor)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var revision = GetArtifactRevision(connection, transaction, revisionId);
        if (revision is null)
        {
            transaction.Rollback();
            return (null!, true);
        }

        if (!string.Equals(
                revision.Status,
                ArtifactRevisionStatuses.Accepted,
                StringComparison.Ordinal)
            || revision.PreviousVersion is null)
        {
            transaction.Rollback();
            return (revision, true);
        }

        SetStatus(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.ResultVersion,
            ArtifactStatus.Superseded);
        // The QA gate reads the newest decision, so a rolled-back result must
        // no longer read as approved there.
        using (var decision = connection.CreateCommand())
        {
            decision.Transaction = transaction;
            decision.CommandText = """
                UPDATE artifact_decisions
                SET decision = 'rejected', comment = 'Rolled back.',
                    actor = $actor, decided_at = $now
                WHERE project_id = $project AND artifact_id = $artifact
                  AND version = $version AND decision = 'approved';
                """;
            decision.Parameters.AddWithValue("$actor", actor);
            decision.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
            decision.Parameters.AddWithValue("$project", revision.ProjectId);
            decision.Parameters.AddWithValue("$artifact", revision.ArtifactId);
            decision.Parameters.AddWithValue("$version", revision.ResultVersion);
            decision.ExecuteNonQuery();
        }

        SetStatus(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.PreviousVersion.Value,
            ArtifactStatus.Approved);
        SetActiveVersion(
            connection,
            transaction,
            revision.ProjectId,
            revision.ArtifactId,
            revision.PreviousVersion.Value);
        if (!UpdateRevision(
            connection,
            transaction,
            revisionId,
            ArtifactRevisionStatuses.Accepted,
            ArtifactRevisionStatuses.RolledBack,
            actor,
            revision.PreviousVersion))
        {
            transaction.Rollback();
            return (GetArtifactRevision(revisionId)!, true);
        }

        transaction.Commit();
        return (GetArtifactRevision(revisionId)!, false);
    }

    private const string RevisionSelect = """
        SELECT revision_id, project_id, artifact_id, source_version, result_version,
               instruction, actor, status, created_at, decided_at, decided_by,
               previous_version
        FROM artifact_revisions
        """;

    private static ArtifactRevisionRecord ReadRevision(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetInt32(3),
        reader.GetInt32(4),
        reader.GetString(5),
        reader.GetString(6),
        reader.GetString(7),
        ParseTimestamp(reader.GetString(8)),
        reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
        reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetInt32(11));

    private static ArtifactRevisionRecord? GetArtifactRevision(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string revisionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"{RevisionSelect} WHERE revision_id = $id;";
        command.Parameters.AddWithValue("$id", revisionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRevision(reader) : null;
    }

    private static int? ReadActiveVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string artifactId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT version FROM artifact_active_versions
            WHERE project_id = $project AND artifact_id = $artifact;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        return command.ExecuteScalar() is { } value
            ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>
    /// Makes one approved version the active version of its family and
    /// supersedes the version that was active before it.
    /// </summary>
    private static void ActivateApprovedVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string artifactId,
        int version)
    {
        var previous = ReadActiveVersion(connection, transaction, projectId, artifactId);
        if (previous == version)
        {
            return;
        }

        if (previous is not null)
        {
            SetStatus(
                connection,
                transaction,
                projectId,
                artifactId,
                previous.Value,
                ArtifactStatus.Superseded);
        }

        SetActiveVersion(connection, transaction, projectId, artifactId, version);
        SetStatus(
            connection,
            transaction,
            projectId,
            artifactId,
            version,
            ArtifactStatus.Approved);
    }

    private static void SetActiveVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string artifactId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO artifact_active_versions (project_id, artifact_id, version, updated_at)
            VALUES ($project, $artifact, $version, $now)
            ON CONFLICT (project_id, artifact_id)
            DO UPDATE SET version = excluded.version, updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        command.ExecuteNonQuery();
    }

    private static void SetStatus(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string artifactId,
        int version,
        string status)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE project_artifacts SET status = $status
            WHERE project_id = $project AND artifact_id = $artifact
              AND version = $version;
            """;
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        command.ExecuteNonQuery();
    }

    private static void WriteDecision(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string artifactId,
        int version,
        string decision,
        string? comment,
        string actor)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO artifact_decisions (
                project_id, artifact_id, version, decision, comment, actor, decided_at)
            VALUES ($project, $artifact, $version, $decision, $comment, $actor, $now);
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$decision", decision);
        command.Parameters.AddWithValue("$comment", (object?)comment ?? DBNull.Value);
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        command.ExecuteNonQuery();
    }

    private static bool UpdateRevision(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string revisionId,
        string expected,
        string status,
        string actor,
        int? previous)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE artifact_revisions
            SET status = $status, decided_at = $now, decided_by = $actor,
                previous_version = COALESCE($previous, previous_version)
            WHERE revision_id = $id AND status = $expected;
            """;
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$previous", (object?)previous ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", revisionId);
        command.Parameters.AddWithValue("$expected", expected);
        return command.ExecuteNonQuery() == 1;
    }
}
