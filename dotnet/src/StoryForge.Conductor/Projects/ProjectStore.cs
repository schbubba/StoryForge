using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.Conductor.Projects;

/// <summary>
/// Stores projects in the same SQLite file as runs, beside the run store. It
/// creates one visible legacy project for runs that predate projects.
/// </summary>
public sealed class ProjectStore : IProjectStore
{
    /// <summary>The stable id of the project that holds pre-project runs.</summary>
    public const string LegacyProjectId = "project_unfiled_runs";

    private const string LegacyProjectName = "Unfiled runs";
    private const string LegacyProjectDescription =
        "Runs that were created before StoryForge had projects.";
    private const string LegacySettingsJson = """{"version":1}""";

    private readonly string _connectionString;

    /// <summary>Opens the store at one SQLite file.</summary>
    public ProjectStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
        }.ToString();
        Initialize();
    }

    /// <summary>The absolute database file.</summary>
    public string DatabasePath { get; }

    /// <summary>The host directory that will hold project files.</summary>
    public string ProjectsDirectory =>
        Path.Combine(Path.GetDirectoryName(DatabasePath)!, "projects");

    /// <summary>The data directory that holds the database and project files.</summary>
    private string DataDirectory => Path.GetDirectoryName(DatabasePath)!;

    /// <summary>Creates the table and files existing runs into the legacy project.</summary>
    public void Initialize()
    {
        using var connection = Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS projects (
                    project_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    description TEXT NULL,
                    status TEXT NOT NULL,
                    settings_json TEXT NOT NULL,
                    root_directory TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    owner_user_id TEXT NULL,
                    organization_id TEXT NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        EnsureOwnerColumn(connection);
        EnsureOrganizationColumn(connection);
        ArtifactSchema.EnsureSlotColumns(connection);
        BackfillLegacyProject(connection);
        BackfillProjectOwners(connection);
        BackfillProjectOrganizations(connection);
        BackfillArtifacts(connection);
        MigrateLegacySettings(connection);
        ProjectStorage.MigrateArtifacts(connection, DataDirectory);
        ProjectStorage.WriteAllManifests(DatabasePath, AllProjectIds(connection));
        using (var drop = connection.CreateCommand())
        {
            drop.CommandText = "DROP TABLE IF EXISTS project_locations;";
            drop.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Gives existing run artifacts one project-owned version through their run.
    /// No lineage is invented: only the producing run and step are recorded.
    /// </summary>
    private static void BackfillArtifacts(SqliteConnection connection)
    {
        if (!TableExists(connection, "run_artifacts")
            || !TableExists(connection, "project_artifacts"))
        {
            return;
        }

        using var transaction = connection.BeginTransaction();
        var missing = new List<(
            string ProjectId,
            string WorkflowId,
            string RunId,
            string StepId,
            int Attempt,
            string Slot,
            string ArtifactId,
            string CreatedAt)>();
        using (var query = connection.CreateCommand())
        {
            query.Transaction = transaction;
            query.CommandText = """
                SELECT r.project_id, r.workflow_id, a.run_id, a.step_id, a.attempt,
                       a.slot, a.artifact_id, a.created_at
                FROM run_artifacts a
                JOIN runs r ON r.run_id = a.run_id
                WHERE r.project_id IS NOT NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM project_artifacts p
                      WHERE p.run_id = a.run_id AND p.step_id = a.step_id
                        AND p.attempt = a.attempt AND p.slot = a.slot)
                ORDER BY r.project_id, r.workflow_id, a.step_id, a.slot,
                         a.created_at, a.run_id, a.attempt;
                """;
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                missing.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt32(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7)));
            }
        }

        var nextVersion = new Dictionary<(string ProjectId, string FamilyId), int>();
        foreach (var row in missing)
        {
            var familyId = ArtifactSchema.FamilyId(
                row.WorkflowId,
                row.StepId,
                row.Slot);
            var key = (row.ProjectId, familyId);
            if (!nextVersion.TryGetValue(key, out var version))
            {
                using var max = connection.CreateCommand();
                max.Transaction = transaction;
                max.CommandText = """
                    SELECT COALESCE(MAX(version), 0) FROM project_artifacts
                    WHERE project_id = $project AND artifact_id = $family;
                    """;
                max.Parameters.AddWithValue("$project", row.ProjectId);
                max.Parameters.AddWithValue("$family", familyId);
                version = Convert.ToInt32(
                    max.ExecuteScalar(),
                    System.Globalization.CultureInfo.InvariantCulture);
            }

            version++;
            nextVersion[key] = version;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR IGNORE INTO project_artifacts (
                    project_id, artifact_id, version, artifact_type, status,
                    content_hash, run_id, step_id, attempt, created_at, slot)
                VALUES (
                    $project, $family, $version, 'step-output', 'draft',
                    $hash, $run, $step, $attempt, $createdAt, $slot);
                """;
            insert.Parameters.AddWithValue("$project", row.ProjectId);
            insert.Parameters.AddWithValue("$family", familyId);
            insert.Parameters.AddWithValue("$version", version);
            insert.Parameters.AddWithValue("$hash", row.ArtifactId);
            insert.Parameters.AddWithValue("$run", row.RunId);
            insert.Parameters.AddWithValue("$step", row.StepId);
            insert.Parameters.AddWithValue("$attempt", row.Attempt);
            insert.Parameters.AddWithValue("$createdAt", row.CreatedAt);
            insert.Parameters.AddWithValue("$slot", row.Slot);
            insert.ExecuteNonQuery();
        }

        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE run_artifacts
            SET project_id = (
                SELECT project_id FROM runs WHERE runs.run_id = run_artifacts.run_id)
            WHERE project_id IS NULL;
            """;
        update.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Creates an active project and returns it.</summary>
    public ProjectRecord Create(
        string name,
        string? description,
        string? settingsJson = null,
        string? ownerUserId = null) =>
        CreateInOrganization(
            name,
            description,
            settingsJson,
            ownerUserId,
            OrganizationIds.LocalOrganization);

    public ProjectRecord CreateInOrganization(
        string name,
        string? description,
        string? settingsJson,
        string? ownerUserId,
        string organizationId)
    {
        var cleanName = ProjectValidation.Name(name);
        var cleanDescription = ProjectValidation.Description(description);
        var cleanSettings = string.IsNullOrWhiteSpace(settingsJson)
            ? ProjectSettings.Empty.ToJson()
            : settingsJson;
        var owner = string.IsNullOrWhiteSpace(ownerUserId)
            ? UserIds.LocalOwner
            : ownerUserId.Trim();
        var org = string.IsNullOrWhiteSpace(organizationId)
            ? OrganizationIds.LocalOrganization
            : organizationId.Trim();
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        var projectId = ProjectIds.New();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO projects (
                project_id, name, description, status, settings_json,
                root_directory, created_at, updated_at, owner_user_id, organization_id)
            VALUES ($id, $name, $description, $status, $settings, $root, $now, $now, $owner, $org);
            """;
        command.Parameters.AddWithValue("$id", projectId);
        command.Parameters.AddWithValue("$name", cleanName);
        command.Parameters.AddWithValue("$description", (object?)cleanDescription ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", ProjectStatuses.Active);
        command.Parameters.AddWithValue("$settings", cleanSettings);
        command.Parameters.AddWithValue("$root", Path.Combine(ProjectsDirectory, projectId));
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$org", org);
        command.ExecuteNonQuery();

        return new ProjectRecord(
            projectId,
            cleanName,
            cleanDescription,
            ProjectStatuses.Active,
            cleanSettings,
            Path.Combine(ProjectsDirectory, projectId),
            nowValue,
            nowValue,
            owner,
            org);
    }

    public ProjectRecord? TransferOwner(string projectId, string ownerUserId)
    {
        var owner = string.IsNullOrWhiteSpace(ownerUserId)
            ? UserIds.LocalOwner
            : ownerUserId.Trim();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = FindProject(connection, transaction, projectId);
        if (current is null)
        {
            return null;
        }

        var updatedAt = NextUpdatedAt(current.UpdatedAt);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE projects SET owner_user_id = $owner, updated_at = $now
            WHERE project_id = $id;
            """;
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$now", Timestamp(updatedAt));
        command.Parameters.AddWithValue("$id", projectId);
        command.ExecuteNonQuery();
        transaction.Commit();
        return current with { OwnerUserId = owner, UpdatedAt = updatedAt };
    }

    /// <summary>Adds the owner column an older project database does not have.</summary>
    private static void EnsureOwnerColumn(SqliteConnection connection)
    {
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(projects);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "owner_user_id", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = "ALTER TABLE projects ADD COLUMN owner_user_id TEXT NULL;";
        alter.ExecuteNonQuery();
    }

    /// <summary>Adds the organization column an older project database does not have.</summary>
    private static void EnsureOrganizationColumn(SqliteConnection connection)
    {
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(projects);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "organization_id", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = "ALTER TABLE projects ADD COLUMN organization_id TEXT NULL;";
        alter.ExecuteNonQuery();
    }

    /// <summary>Places every legacy project in the default local organization.</summary>
    private static void BackfillProjectOrganizations(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE projects SET organization_id = $org
            WHERE organization_id IS NULL OR trim(organization_id) = '';
            """;
        command.Parameters.AddWithValue("$org", OrganizationIds.LocalOrganization);
        command.ExecuteNonQuery();
    }

    /// <summary>Gives every existing project the local owner, including legacy rows.</summary>
    private static void BackfillProjectOwners(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE projects SET owner_user_id = $owner
            WHERE owner_user_id IS NULL OR trim(owner_user_id) = '';
            """;
        command.Parameters.AddWithValue("$owner", UserIds.LocalOwner);
        command.ExecuteNonQuery();
    }

    /// <summary>Every project id, for a manifest pass after migration.</summary>
    private static IReadOnlyList<string> AllProjectIds(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id FROM projects ORDER BY project_id;";
        using var reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// Gives the legacy project the versioned settings shape. An old database
    /// used a marker key that is not a safe project setting.
    /// </summary>
    private static void MigrateLegacySettings(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE projects SET settings_json = '{"version":1}'
            WHERE project_id = $id AND settings_json = '{"legacy":true}';
            """;
        command.Parameters.AddWithValue("$id", LegacyProjectId);
        command.ExecuteNonQuery();
    }

    /// <summary>Reads one project, or null.</summary>
    public ProjectRecord? Get(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return null;
        }

        using var connection = Open();
        return FindProject(connection, null, projectId);
    }

    private static ProjectRecord? FindProject(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string projectId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM projects WHERE project_id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadProject(reader) : null;
    }

    /// <summary>Projects by most recent change, with their run counts.</summary>
    public IReadOnlyList<ProjectSummaryRecord> List(
        bool includeArchived,
        int limit = 50,
        int offset = 0)
    {
        using var connection = Open();
        var hasRuns = TableExists(connection, "runs");
        using var command = connection.CreateCommand();
        command.CommandText = hasRuns
            ? """
                SELECT p.*, (
                    SELECT COUNT(*) FROM runs r WHERE r.project_id = p.project_id
                ) AS run_count
                FROM projects p
                WHERE $all = 1 OR p.status = $active
                ORDER BY p.updated_at DESC, p.project_id
                LIMIT $limit OFFSET $offset;
                """
            : """
                SELECT p.*, 0 AS run_count
                FROM projects p
                WHERE $all = 1 OR p.status = $active
                ORDER BY p.updated_at DESC, p.project_id
                LIMIT $limit OFFSET $offset;
                """;
        command.Parameters.AddWithValue("$all", includeArchived ? 1 : 0);
        command.Parameters.AddWithValue("$active", ProjectStatuses.Active);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
        command.Parameters.AddWithValue("$offset", Math.Max(0, offset));
        using var reader = command.ExecuteReader();
        var projects = new List<ProjectSummaryRecord>();
        while (reader.Read())
        {
            projects.Add(new(
                ReadProject(reader),
                Convert.ToInt32(
                    reader.GetInt64(reader.GetOrdinal("run_count")),
                    CultureInfo.InvariantCulture)));
        }

        return projects;
    }

    /// <summary>Updates the name and description. A null field stays unchanged.</summary>
    public ProjectRecord? Update(string projectId, string? name, string? description)
    {
        var result = UpdateIfMatch(projectId, name, description, null, null);
        return result.Outcome == ProjectConditionalOutcome.Success
            ? result.Project
            : null;
    }

    /// <summary>
    /// Updates a project when the If-Match precondition still names its current
    /// state. The ETag check and write share one immediate transaction.
    /// </summary>
    public ProjectConditionalResult UpdateIfMatch(
        string projectId,
        string? name,
        string? description,
        string? settingsJson,
        string? ifMatchHeader)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = FindProject(connection, transaction, projectId);
        if (current is null)
        {
            return new(ProjectConditionalOutcome.NotFound, null);
        }

        if (!ProjectEtags.MatchesIfMatch(ifMatchHeader, ProjectEtags.For(current)))
        {
            return new(ProjectConditionalOutcome.PreconditionFailed, null);
        }

        var cleanName = name is null ? current.Name : ProjectValidation.Name(name);
        var cleanDescription = description is null
            ? current.Description
            : ProjectValidation.Description(description);
        var storedSettings = settingsJson ?? current.SettingsJson;
        var updatedAt = NextUpdatedAt(current.UpdatedAt);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE projects
                SET name = $name, description = $description,
                    settings_json = $settings, updated_at = $now
                WHERE project_id = $id;
                """;
            command.Parameters.AddWithValue("$name", cleanName);
            command.Parameters.AddWithValue(
                "$description",
                (object?)cleanDescription ?? DBNull.Value);
            command.Parameters.AddWithValue("$settings", storedSettings);
            command.Parameters.AddWithValue("$now", Timestamp(updatedAt));
            command.Parameters.AddWithValue("$id", projectId);
            if (command.ExecuteNonQuery() == 0)
            {
                return new(ProjectConditionalOutcome.NotFound, null);
            }
        }

        transaction.Commit();
        return new(
            ProjectConditionalOutcome.Success,
            current with
            {
                Name = cleanName,
                Description = cleanDescription,
                SettingsJson = storedSettings,
                UpdatedAt = updatedAt,
            });
    }

    public void DeleteForAuditRollback(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM projects WHERE project_id = $id";
        command.Parameters.AddWithValue("$id", projectId);
        command.ExecuteNonQuery();
        var directory = Path.Combine(ProjectsDirectory, projectId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public void RestoreForAuditRollback(ProjectRecord project)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE projects
            SET name = $name, description = $description, status = $status,
                settings_json = $settings, updated_at = $updated,
                owner_user_id = $owner, organization_id = $org
            WHERE project_id = $id
            """;
        command.Parameters.AddWithValue("$id", project.ProjectId);
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue(
            "$description",
            (object?)project.Description ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", project.Status);
        command.Parameters.AddWithValue("$settings", project.SettingsJson);
        command.Parameters.AddWithValue("$updated", Timestamp(project.UpdatedAt));
        command.Parameters.AddWithValue("$owner", project.OwnerUserId ?? UserIds.LocalOwner);
        command.Parameters.AddWithValue(
            "$org",
            project.OrganizationId ?? OrganizationIds.LocalOrganization);
        command.ExecuteNonQuery();
    }

    /// <summary>Moves a project to a new status, or returns null when it is absent.</summary>
    public ProjectRecord? SetStatus(string projectId, string status)
    {
        if (!ProjectStatuses.IsValid(status))
        {
            throw new ArgumentException(
                $"Project status must be '{ProjectStatuses.Active}' or '{ProjectStatuses.Archived}'.",
                nameof(status));
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = FindProject(connection, transaction, projectId);
        if (current is null)
        {
            return null;
        }

        if (status == ProjectStatuses.Archived)
        {
            var blocking = ActiveRunIds(connection, transaction, projectId);
            if (blocking.Count > 0)
            {
                throw new ProjectArchiveBlockedException(
                    $"Project '{projectId}' has active runs, so it cannot be archived. "
                    + "Wait for these runs to finish, fail or be cancelled.",
                    blocking);
            }
        }

        var updatedAt = NextUpdatedAt(current.UpdatedAt);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE projects SET status = $status, updated_at = $now
                WHERE project_id = $id;
                """;
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$now", Timestamp(updatedAt));
            command.Parameters.AddWithValue("$id", projectId);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }
        }

        transaction.Commit();
        return current with { Status = status, UpdatedAt = updatedAt };
    }

    /// <summary>
    /// Changes status when the If-Match precondition still names the current
    /// state. The check, active-run guard and write share one transaction.
    /// </summary>
    public ProjectConditionalResult SetStatusIfMatch(
        string projectId,
        string status,
        string? ifMatchHeader)
    {
        if (!ProjectStatuses.IsValid(status))
        {
            throw new ArgumentException(
                $"Project status must be '{ProjectStatuses.Active}' or '{ProjectStatuses.Archived}'.",
                nameof(status));
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = FindProject(connection, transaction, projectId);
        if (current is null)
        {
            return new(ProjectConditionalOutcome.NotFound, null);
        }

        if (!ProjectEtags.MatchesIfMatch(ifMatchHeader, ProjectEtags.For(current)))
        {
            return new(ProjectConditionalOutcome.PreconditionFailed, null);
        }

        if (current.Status == status)
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' is already {status}.");
        }

        if (status == ProjectStatuses.Archived)
        {
            var blocking = ActiveRunIds(connection, transaction, projectId);
            if (blocking.Count > 0)
            {
                throw new ProjectArchiveBlockedException(
                    $"Project '{projectId}' has active runs, so it cannot be archived. "
                    + "Wait for these runs to finish, fail or be cancelled.",
                    blocking);
            }
        }

        var updatedAt = NextUpdatedAt(current.UpdatedAt);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE projects SET status = $status, updated_at = $now
                WHERE project_id = $id;
                """;
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$now", Timestamp(updatedAt));
            command.Parameters.AddWithValue("$id", projectId);
            if (command.ExecuteNonQuery() == 0)
            {
                return new(ProjectConditionalOutcome.NotFound, null);
            }
        }

        transaction.Commit();
        return new(
            ProjectConditionalOutcome.Success,
            current with { Status = status, UpdatedAt = updatedAt });
    }

    /// <summary>
    /// Runs of one project that are queued, running or waiting for approval.
    /// The archive check reads them in the same transaction as the status
    /// change.
    /// </summary>
    private static IReadOnlyList<string> ActiveRunIds(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId)
    {
        if (!TableExists(connection, "runs"))
        {
            return [];
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT run_id FROM runs
            WHERE project_id = $project
              AND status IN ('queued', 'running', 'waiting_for_approval')
            ORDER BY created_at, rowid;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var runIds = new List<string>();
        while (reader.Read())
        {
            runIds.Add(reader.GetString(0));
        }

        return runIds;
    }

    /// <summary>Replaces the safe settings JSON, or returns null when absent.</summary>
    public ProjectRecord? UpdateSettings(string projectId, string settingsJson)
    {
        ArgumentNullException.ThrowIfNull(settingsJson);

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = FindProject(connection, transaction, projectId);
        if (current is null)
        {
            return null;
        }

        var updatedAt = NextUpdatedAt(current.UpdatedAt);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE projects SET settings_json = $settings, updated_at = $now
            WHERE project_id = $id;
            """;
        command.Parameters.AddWithValue("$settings", settingsJson);
        command.Parameters.AddWithValue("$now", Timestamp(updatedAt));
        command.Parameters.AddWithValue("$id", projectId);
        command.ExecuteNonQuery();
        transaction.Commit();
        return current with { SettingsJson = settingsJson, UpdatedAt = updatedAt };
    }

    /// <summary>
    /// Creates the legacy project only when at least one run has no project,
    /// then files every such run into it. A fresh database gets no empty
    /// legacy project.
    /// </summary>
    private void BackfillLegacyProject(SqliteConnection connection)
    {
        if (!TableExists(connection, "runs"))
        {
            return;
        }

        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM runs WHERE project_id IS NULL;";
            var orphans = Convert.ToInt32(
                count.ExecuteScalar(),
                CultureInfo.InvariantCulture);
            if (orphans == 0)
            {
                return;
            }
        }

        var now = Timestamp(DateTimeOffset.UtcNow);
        using var transaction = connection.BeginTransaction();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR IGNORE INTO projects (
                    project_id, name, description, status, settings_json,
                    root_directory, created_at, updated_at, owner_user_id)
                VALUES ($id, $name, $description, $status, $settings, $root, $now, $now, $owner);
                """;
            insert.Parameters.AddWithValue("$id", LegacyProjectId);
            insert.Parameters.AddWithValue("$name", LegacyProjectName);
            insert.Parameters.AddWithValue("$description", LegacyProjectDescription);
            insert.Parameters.AddWithValue("$status", ProjectStatuses.Active);
            insert.Parameters.AddWithValue("$settings", LegacySettingsJson);
            insert.Parameters.AddWithValue(
                "$root",
                Path.Combine(ProjectsDirectory, LegacyProjectId));
            insert.Parameters.AddWithValue("$now", now);
            insert.Parameters.AddWithValue("$owner", UserIds.LocalOwner);
            insert.ExecuteNonQuery();
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE runs SET project_id = $id WHERE project_id IS NULL;";
            update.Parameters.AddWithValue("$id", LegacyProjectId);
            update.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static ProjectRecord ReadProject(SqliteDataReader reader)
    {
        var ownerOrdinal = reader.GetOrdinal("owner_user_id");
        return new ProjectRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            DateTimeOffset.Parse(
                reader.GetString(6),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind),
            DateTimeOffset.Parse(
                reader.GetString(7),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind),
            reader.IsDBNull(ownerOrdinal) ? null : reader.GetString(ownerOrdinal),
            reader.IsDBNull(reader.GetOrdinal("organization_id"))
                ? null
                : reader.GetString(reader.GetOrdinal("organization_id")));
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static DateTimeOffset NextUpdatedAt(DateTimeOffset current)
    {
        var now = DateTimeOffset.UtcNow;
        return now > current ? now : current.AddTicks(1);
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
