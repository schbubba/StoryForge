using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Conductor.Projects;

/// <summary>
/// One archive per project. It holds the project rows in a small SQLite file,
/// the project directory with artifact files and package snapshots, and a
/// format marker. The format version is checked before any row is written.
/// </summary>
public static class ProjectBackup
{
    /// <summary>The archive format this host writes and reads.</summary>
    public const string FormatName = "storyforge-project";

    /// <summary>The only archive version this host reads.</summary>
    public const int FormatVersion = 1;

    /// <summary>
    /// The project tables copied into an archive and back. Diagnostic
    /// occurrences are intentionally excluded: they are local operational
    /// history and a restore must not import stale rows or overwrite the live
    /// diagnostics table.
    /// </summary>
    private static readonly (string Table, string Scope)[] ProjectTables =
    [
        ("projects", "project_id = $id"),
        ("runs", "project_id = $id"),
        ("run_steps", "run_id IN (SELECT run_id FROM main.runs WHERE project_id = $id)"),
        ("run_feedback", "run_id IN (SELECT run_id FROM main.runs WHERE project_id = $id)"),
        ("run_events", "run_id IN (SELECT run_id FROM main.runs WHERE project_id = $id)"),
        ("approvals", "run_id IN (SELECT run_id FROM main.runs WHERE project_id = $id)"),
        ("run_artifacts", "run_id IN (SELECT run_id FROM main.runs WHERE project_id = $id)"),
        ("project_artifacts", "project_id = $id"),
        ("project_artifact_edges", "project_id = $id"),
        ("project_uploads", "project_id = $id"),
    ];

    /// <summary>Writes one project archive and returns the file path.</summary>
    public static string Create(
        string databasePath,
        string projectId,
        string archivePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);

        var projectDirectory = ProjectStorage.ProjectDirectory(databasePath, projectId);
        using (var check = Connect(databasePath))
        {
            using var command = check.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM projects WHERE project_id = $id;";
            command.Parameters.AddWithValue("$id", projectId);
            if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                throw new KeyNotFoundException($"Project '{projectId}' was not found.");
            }
        }

        var staging = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var rows = Path.Combine(staging, "project.db");
            ExportRows(databasePath, projectId, rows);
            if (Directory.Exists(projectDirectory))
            {
                ProjectStorage.CopyDirectory(
                    projectDirectory,
                    Path.Combine(staging, "project"));
            }

            File.WriteAllText(
                Path.Combine(staging, "format.json"),
                new JsonObject
                {
                    ["format"] = FormatName,
                    ["version"] = FormatVersion,
                    ["projectId"] = projectId,
                    ["createdAt"] = DateTimeOffset.UtcNow.ToString(
                        "O",
                        CultureInfo.InvariantCulture),
                }.ToJsonString());

            var fullArchive = Path.GetFullPath(archivePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullArchive)!);
            if (File.Exists(fullArchive))
            {
                File.Delete(fullArchive);
            }

            ZipFile.CreateFromDirectory(staging, fullArchive);
            return fullArchive;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>
    /// Restores one archive. An unknown format version, or an existing project
    /// without <paramref name="overwrite"/>, is refused before any write.
    /// Returns the restored project id.
    /// </summary>
    public static string Restore(
        string databasePath,
        string archivePath,
        bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException(
                $"The backup file '{archivePath}' was not found.",
                archivePath);
        }

        var staging = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var archiveRoot = ExtractSafely(archivePath, staging);
            var (projectId, rows) = ReadFormat(archiveRoot);
            EnsureProjectIsReplaceable(databasePath, projectId, overwrite);

            var projectDirectory = ProjectStorage.ProjectDirectory(databasePath, projectId);
            var projectSource = Path.Combine(archiveRoot, "project");

            // Copy first and rows second, keeping the old tree intact until the
            // new files are complete. Stale files are pruned only after the row
            // import commits, so an interruption cannot point rows at missing files.
            if (Directory.Exists(projectSource))
            {
                ProjectStorage.CopyDirectory(projectSource, projectDirectory);
            }

            using (var connection = Connect(databasePath))
            {
                ImportRows(connection, rows, projectId, overwrite);
            }

            RewriteRestoredPaths(databasePath, projectId);
            PruneProjectFiles(projectSource, projectDirectory);
            ProjectStorage.WriteManifest(databasePath, projectId);
            return projectId;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private static void PruneProjectFiles(string archiveProject, string projectDirectory)
    {
        if (!Directory.Exists(projectDirectory))
        {
            return;
        }

        if (!Directory.Exists(archiveProject))
        {
            Directory.Delete(projectDirectory, recursive: true);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(
            projectDirectory,
            "*",
            SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(projectDirectory, file);
            if (!File.Exists(Path.Combine(archiveProject, relative)))
            {
                File.Delete(file);
            }
        }

        foreach (var directory in Directory
            .EnumerateDirectories(projectDirectory, "*", SearchOption.AllDirectories)
            .OrderByDescending(path => path.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
    }

    private static (string ProjectId, string Rows) ReadFormat(string archiveRoot)
    {
        var formatPath = Path.Combine(archiveRoot, "format.json");
        if (!File.Exists(formatPath))
        {
            throw new InvalidOperationException(
                "The backup has no format marker, so this host cannot read it.");
        }

        JsonNode format;
        try
        {
            format = JsonNode.Parse(File.ReadAllText(formatPath))
                ?? throw new InvalidOperationException("The backup format marker is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "The backup format marker is not valid JSON.",
                exception);
        }

        var name = format["format"]?.GetValue<string>();
        var version = format["version"]?.GetValue<int>();
        var projectId = format["projectId"]?.GetValue<string>();
        if (name != FormatName)
        {
            throw new InvalidOperationException(
                $"The backup format '{name}' is not a {FormatName} archive.");
        }

        if (version != FormatVersion)
        {
            throw new InvalidOperationException(
                $"The backup format version {version} is not supported; this host "
                + $"reads version {FormatVersion}.");
        }

        if (string.IsNullOrWhiteSpace(projectId)
            || !ProjectStorage.IsSafeProjectId(projectId))
        {
            throw new InvalidOperationException(
                "The backup does not name a safe project id.");
        }

        var rows = Path.Combine(archiveRoot, "project.db");
        if (!File.Exists(rows))
        {
            throw new InvalidOperationException(
                "The backup has no project database rows.");
        }

        return (projectId, rows);
    }

    private static void EnsureProjectIsReplaceable(
        string databasePath,
        string projectId,
        bool overwrite)
    {
        using var connection = Connect(databasePath);
        using var check = connection.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM projects WHERE project_id = $id;";
        check.Parameters.AddWithValue("$id", projectId);
        if (Convert.ToInt32(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0
            && !overwrite)
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' already exists. Pass --force to replace it.");
        }
    }

    private static void ExportRows(string databasePath, string projectId, string target)
    {
        using var connection = Connect(databasePath);
        using (var attach = connection.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $target AS backup;";
            attach.Parameters.AddWithValue("$target", target);
            attach.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();
        foreach (var (table, scope) in ProjectTables)
        {
            // A database written before a table existed has no rows to copy.
            if (TryColumns(connection, transaction, table) is not { } columns)
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                $"CREATE TABLE backup.\"{table}\" AS SELECT {SelectList(columns)} "
                + $"FROM main.\"{table}\" WHERE {scope};";
            command.Parameters.AddWithValue("$id", projectId);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        using var detach = connection.CreateCommand();
        detach.CommandText = "DETACH DATABASE backup;";
        detach.ExecuteNonQuery();
    }

    private static void ImportRows(
        SqliteConnection connection,
        string archiveRows,
        string projectId,
        bool overwrite)
    {
        using (var attach = connection.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $source AS backup;";
            attach.Parameters.AddWithValue("$source", archiveRows);
            attach.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();
        if (overwrite)
        {
            if (TryColumns(connection, transaction, "project_uploads") is not null)
            {
                using var uploads = connection.CreateCommand();
                uploads.Transaction = transaction;
                uploads.CommandText =
                    "DELETE FROM project_uploads WHERE project_id = $id;";
                uploads.Parameters.AddWithValue("$id", projectId);
                uploads.ExecuteNonQuery();
            }

            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM project_artifact_edges WHERE project_id = $id;
                DELETE FROM project_artifacts WHERE project_id = $id;
                DELETE FROM run_artifacts WHERE run_id IN
                  (SELECT run_id FROM runs WHERE project_id = $id);
                DELETE FROM approvals WHERE run_id IN
                  (SELECT run_id FROM runs WHERE project_id = $id);
                DELETE FROM run_events WHERE run_id IN
                  (SELECT run_id FROM runs WHERE project_id = $id);
                DELETE FROM run_feedback WHERE run_id IN
                  (SELECT run_id FROM runs WHERE project_id = $id);
                DELETE FROM run_steps WHERE run_id IN
                  (SELECT run_id FROM runs WHERE project_id = $id);
                DELETE FROM runs WHERE project_id = $id;
                DELETE FROM projects WHERE project_id = $id;
                """;
            delete.Parameters.AddWithValue("$id", projectId);
            delete.ExecuteNonQuery();
        }

        // An archive can come from an older host: it may carry columns this
        // schema removed or lack columns added later. Insert only the columns
        // shared by the archive and the target; target defaults fill the rest.
        foreach (var (table, _) in ProjectTables)
        {
            // An archive written before a table existed carries no rows for it.
            if (TryColumns(connection, transaction, table, "backup") is not { } archiveColumns)
            {
                continue;
            }

            var targetColumns = TryColumns(connection, transaction, table);
            // A target database written before the table existed gets the
            // archive's own statement, so keys and constraints return with it.
            if (targetColumns is null)
            {
                using var read = connection.CreateCommand();
                read.Transaction = transaction;
                read.CommandText =
                    "SELECT sql FROM backup.sqlite_master "
                    + "WHERE type = 'table' AND name = $name;";
                read.Parameters.AddWithValue("$name", table);
                var statement = read.ExecuteScalar() as string;
                if (string.IsNullOrWhiteSpace(statement))
                {
                    throw new InvalidOperationException(
                        $"The archive has no table '{table}'.");
                }

                using var create = connection.CreateCommand();
                create.Transaction = transaction;
                create.CommandText = statement;
                create.ExecuteNonQuery();
                targetColumns = archiveColumns;
            }

            var targetSet = targetColumns.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var columns = archiveColumns
                .Where(column => targetSet.Contains(column))
                .ToList();
            if (columns.Count == 0)
            {
                throw new InvalidOperationException(
                    $"The archive table '{table}' shares no columns with this host.");
            }

            var columnList = string.Join(", ", columns.Select(column => $"\"{column}\""));
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                $"INSERT OR REPLACE INTO main.\"{table}\" ({columnList}) "
                + $"SELECT {columnList} FROM backup.\"{table}\";";
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        using var detach = connection.CreateCommand();
        detach.CommandText = "DETACH DATABASE backup;";
        detach.ExecuteNonQuery();
    }

    /// <summary>The columns of a table, or null when the table is absent.</summary>
    private static IReadOnlyList<string>? TryColumns(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string schema = "main")
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA {schema}.table_info(\"{table}\");";
        using var reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return columns.Count == 0 ? null : columns;
    }

    private static string SelectList(IReadOnlyList<string> columns) =>
        string.Join(", ", columns.Select(column => $"\"{column}\""));

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A restored row keeps paths of the host that wrote the backup. Point the
    /// project root and each snapshot at this host's copy.
    /// </summary>
    private static void RewriteRestoredPaths(string databasePath, string projectId)
    {
        var projectDirectory = ProjectStorage.ProjectDirectory(databasePath, projectId);
        var packages = ProjectStorage.PackagesDirectory(databasePath, projectId);
        using var connection = Connect(databasePath);
        var hasOwner = HasColumn(connection, "projects", "owner_user_id");
        var hasOrganization = HasColumn(connection, "projects", "organization_id");
        using (var root = connection.CreateCommand())
        {
            var assignments = new List<string> { "root_directory = $root" };
            if (hasOwner)
            {
                assignments.Add("owner_user_id = $owner");
            }

            if (hasOrganization)
            {
                assignments.Add("organization_id = $org");
            }

            root.CommandText =
                $"UPDATE projects SET {string.Join(", ", assignments)} WHERE project_id = $id;";
            root.Parameters.AddWithValue("$root", projectDirectory);
            if (hasOwner)
            {
                root.Parameters.AddWithValue("$owner", UserIds.LocalOwner);
            }

            if (hasOrganization)
            {
                root.Parameters.AddWithValue("$org", OrganizationIds.LocalOrganization);
            }

            root.Parameters.AddWithValue("$id", projectId);
            root.ExecuteNonQuery();
        }

        var snapshots = new List<(string RunId, string Path)>();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = """
                SELECT run_id, package_hash FROM runs
                WHERE project_id = $id AND package_hash IS NOT NULL;
                """;
            read.Parameters.AddWithValue("$id", projectId);
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                var path = Path.Combine(packages, reader.GetString(1));
                if (Directory.Exists(path))
                {
                    snapshots.Add((reader.GetString(0), path));
                }
            }
        }

        foreach (var (runId, path) in snapshots)
        {
            using var update = connection.CreateCommand();
            update.CommandText =
                "UPDATE runs SET package_snapshot_path = $path WHERE run_id = $run;";
            update.Parameters.AddWithValue("$path", path);
            update.Parameters.AddWithValue("$run", runId);
            update.ExecuteNonQuery();
        }
    }

    private static SqliteConnection Connect(string databasePath)
    {
        // No pooling: an attached file must close before the archive or the
        // staging directory is deleted.
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        return connection;
    }

    private static string ExtractSafely(string archivePath, string staging)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var root = Path.GetFullPath(staging);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }

            var destination = Path.GetFullPath(
                Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(
                    root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The backup contains a path outside the archive.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }

        return root;
    }

}
