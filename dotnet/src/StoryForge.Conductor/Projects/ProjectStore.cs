using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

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
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS project_locations (
                    project_id TEXT NOT NULL,
                    location_id TEXT NOT NULL,
                    name TEXT NOT NULL,
                    description TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (project_id, location_id)
                );
                """;
            command.ExecuteNonQuery();
        }

        ArtifactSchema.EnsureSlotColumns(connection);
        BackfillLegacyProject(connection);
        BackfillArtifacts(connection);
        MigrateLegacySettings(connection);
        ProjectStorage.MigrateArtifacts(connection, DataDirectory);
        ProjectStorage.WriteAllManifests(DatabasePath, AllProjectIds(connection));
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
                    episode_id, content_hash, record_id, run_id, step_id, attempt,
                    created_at, slot)
                VALUES (
                    $project, $family, $version, 'step-output', 'draft',
                    NULL, $hash, NULL, $run, $step, $attempt, $createdAt, $slot);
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
    public ProjectRecord Create(string name, string? description, string? settingsJson = null)
    {
        var cleanName = ProjectValidation.Name(name);
        var cleanDescription = ProjectValidation.Description(description);
        var cleanSettings = string.IsNullOrWhiteSpace(settingsJson)
            ? ProjectSettings.Empty.ToJson()
            : settingsJson;
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        var projectId = ProjectIds.New();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO projects (
                project_id, name, description, status, settings_json,
                root_directory, created_at, updated_at)
            VALUES ($id, $name, $description, $status, $settings, $root, $now, $now);
            """;
        command.Parameters.AddWithValue("$id", projectId);
        command.Parameters.AddWithValue("$name", cleanName);
        command.Parameters.AddWithValue("$description", (object?)cleanDescription ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", ProjectStatuses.Active);
        command.Parameters.AddWithValue("$settings", cleanSettings);
        command.Parameters.AddWithValue("$root", Path.Combine(ProjectsDirectory, projectId));
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();

        return new ProjectRecord(
            projectId,
            cleanName,
            cleanDescription,
            ProjectStatuses.Active,
            cleanSettings,
            Path.Combine(ProjectsDirectory, projectId),
            nowValue,
            nowValue);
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
                Convert.ToInt32(reader.GetInt64(8), CultureInfo.InvariantCulture)));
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

    /// <summary>Locations of one project in stable order. Unknown projects return an empty list.</summary>
    public IReadOnlyList<ProjectLocationRecord> ListLocations(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT project_id, location_id, name, description, created_at, updated_at
            FROM project_locations WHERE project_id = $project
            ORDER BY name COLLATE NOCASE, location_id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var locations = new List<ProjectLocationRecord>();
        while (reader.Read())
        {
            locations.Add(ReadLocation(reader));
        }

        return locations;
    }

    /// <summary>Adds one location. An unknown project returns null.</summary>
    public ProjectLocationRecord? CreateLocation(
        string projectId,
        string name,
        string? description)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!ProjectExists(connection, transaction, projectId))
        {
            return null;
        }

        var cleanName = ProjectContentValidation.Name(name, "location");
        var cleanDescription = ProjectContentValidation.Description(description);
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        var location = new ProjectLocationRecord(
            projectId,
            $"location_{Guid.NewGuid():N}",
            cleanName,
            cleanDescription,
            nowValue,
            nowValue);

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO project_locations (
                    project_id, location_id, name, description, created_at, updated_at)
                VALUES ($project, $id, $name, $description, $now, $now);
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$id", location.LocationId);
            command.Parameters.AddWithValue("$name", cleanName);
            command.Parameters.AddWithValue(
                "$description",
                (object?)cleanDescription ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now);
            command.ExecuteNonQuery();
        }

        TouchProject(connection, transaction, projectId);
        transaction.Commit();
        return location;
    }

    /// <summary>Changes one location. A null field stays unchanged; an unknown row returns null.</summary>
    public ProjectLocationRecord? UpdateLocation(
        string projectId,
        string locationId,
        string? name,
        string? description)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!LocationExists(connection, transaction, projectId, locationId))
        {
            return null;
        }

        var cleanName = name is null
            ? null
            : ProjectContentValidation.Name(name, "location");
        var cleanDescription = description is null
            ? null
            : ProjectContentValidation.Description(description);
        ProjectLocationRecord? updated = null;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE project_locations
                SET name = COALESCE($name, name),
                    description = CASE WHEN $hasDescription = 1
                        THEN $description ELSE description END,
                    updated_at = $now
                WHERE project_id = $project AND location_id = $id
                RETURNING project_id, location_id, name, description,
                    created_at, updated_at;
                """;
            command.Parameters.AddWithValue("$name", (object?)cleanName ?? DBNull.Value);
            command.Parameters.AddWithValue("$hasDescription", description is not null);
            command.Parameters.AddWithValue(
                "$description",
                (object?)cleanDescription ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$id", locationId);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                updated = ReadLocation(reader);
            }
        }

        if (updated is null)
        {
            return null;
        }

        TouchProject(connection, transaction, projectId);
        transaction.Commit();
        return updated;
    }

    /// <summary>Removes one location. False when it is absent.</summary>
    public bool DeleteLocation(string projectId, string locationId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        int changed;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                "DELETE FROM project_locations WHERE project_id = $project AND location_id = $id;";
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$id", locationId);
            changed = command.ExecuteNonQuery();
        }

        if (changed == 0)
        {
            return false;
        }

        TouchProject(connection, transaction, projectId);
        transaction.Commit();
        return true;
    }

    private static bool ProjectExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM projects WHERE project_id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        return command.ExecuteScalar() is not null;
    }

    private static bool LocationExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string locationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM project_locations
            WHERE project_id = $project AND location_id = $id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$id", locationId);
        return command.ExecuteScalar() is not null;
    }

    private static void TouchProject(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId)
    {
        var current = FindProject(connection, transaction, projectId);
        if (current is null)
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE projects SET updated_at = $now WHERE project_id = $id;";
        command.Parameters.AddWithValue(
            "$now",
            Timestamp(NextUpdatedAt(current.UpdatedAt)));
        command.Parameters.AddWithValue("$id", projectId);
        command.ExecuteNonQuery();
    }

    private static ProjectLocationRecord ReadLocation(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        DateTimeOffset.Parse(
            reader.GetString(4),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(
            reader.GetString(5),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind));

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
                    root_directory, created_at, updated_at)
                VALUES ($id, $name, $description, $status, $settings, $root, $now, $now);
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

    private static ProjectRecord ReadProject(SqliteDataReader reader) => new(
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
            DateTimeStyles.RoundtripKind));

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
