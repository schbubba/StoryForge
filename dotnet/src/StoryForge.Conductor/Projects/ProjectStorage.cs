using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Conductor.Projects;

/// <summary>
/// The on-disk layout of one project. Artifact files and package snapshots
/// live below <c>&lt;data&gt;/projects/&lt;projectId&gt;/</c>, so one project
/// directory is a complete copy unit. Rows keep a relative path; no absolute
/// path leaves the host.
/// </summary>
public static class ProjectStorage
{
    /// <summary>The data directory that holds the database.</summary>
    public static string DataDirectory(string databasePath) =>
        Path.GetDirectoryName(Path.GetFullPath(databasePath))!;

    /// <summary>The directory that holds one project.</summary>
    public static string ProjectDirectory(string databasePath, string projectId) =>
        Path.Combine(DataDirectory(databasePath), "projects", projectId);

    /// <summary>The artifact files of one project.</summary>
    public static string ArtifactsDirectory(string databasePath, string projectId) =>
        Path.Combine(ProjectDirectory(databasePath, projectId), "artifacts");

    /// <summary>The package snapshots of one project.</summary>
    public static string PackagesDirectory(string databasePath, string projectId) =>
        Path.Combine(ProjectDirectory(databasePath, projectId), "packages");

    /// <summary>The database-relative path of one new artifact file.</summary>
    public static string ArtifactRelativePath(string projectId, string fileName) =>
        Path.Combine("projects", projectId, "artifacts", fileName)
            .Replace('\\', '/');

    /// <summary>
    /// Copies a package into the project once per content hash. A second run
    /// with the same hash reuses the snapshot. The copy is staged and then
    /// renamed, so a crash never leaves a partial snapshot under the final name.
    /// </summary>
    public static string EnsurePackageSnapshot(
        string databasePath,
        string projectId,
        string packageDirectory,
        string packageHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageHash);

        if (packageHash.Length != 64 || !packageHash.All(Uri.IsHexDigit))
        {
            throw new ArgumentException(
                "A package snapshot needs the SHA-256 content hash.",
                nameof(packageHash));
        }

        var packages = PackagesDirectory(databasePath, projectId);
        var target = Path.Combine(packages, packageHash);
        if (Directory.Exists(target))
        {
            return target;
        }

        Directory.CreateDirectory(packages);
        var staging = Path.Combine(packages, $".staging-{Guid.NewGuid():N}");
        try
        {
            CopyDirectory(packageDirectory, staging);
            try
            {
                Directory.Move(staging, target);
            }
            catch (IOException) when (Directory.Exists(target))
            {
                // Another run copied the same hash first.
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }

        return target;
    }

    /// <summary>
    /// Copies artifact files of projects from the global directory into each
    /// project directory and updates the rows. It keeps the old files. Copy
    /// first, row second: a crash
    /// leaves the old file or the new file, never neither. Running it again
    /// skips files that are already in place.
    /// </summary>
    public static void MigrateArtifacts(SqliteConnection connection, string dataDirectory)
    {
        ArtifactSchema.EnsureSlotColumns(connection);
        if (!TableExists(connection, "run_artifacts") || !TableExists(connection, "runs"))
        {
            return;
        }

        var moves = new List<(
            string RunId,
            string StepId,
            int Attempt,
            string Slot,
            string ArtifactId,
            string From,
            string To)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT a.run_id, a.step_id, a.attempt, a.slot, a.artifact_id,
                       a.relative_path, r.project_id
                FROM run_artifacts a
                JOIN runs r ON r.run_id = a.run_id
                WHERE r.project_id IS NOT NULL
                  AND (a.relative_path LIKE 'artifacts/%'
                       OR a.relative_path LIKE 'artifacts\%');
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var from = reader.GetString(5);
                var fileName = Path.GetFileName(from.Replace('\\', '/'));
                var to = ArtifactRelativePath(reader.GetString(6), fileName);
                moves.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    from,
                    to));
            }
        }

        foreach (var (runId, stepId, attempt, slot, artifactId, from, to) in moves)
        {
            var source = Path.Combine(
                dataDirectory,
                from.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
            var target = Path.Combine(
                dataDirectory,
                to.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(target) || !HashMatches(target, artifactId))
            {
                if (!File.Exists(source))
                {
                    // The bytes are already gone; leave the row alone.
                    continue;
                }

                // Copy to a temporary name, then rename: a crash mid-copy leaves
                // no truncated file under the final name.
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var staged = $"{target}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.Copy(source, staged);
                    File.Move(staged, target, overwrite: true);
                }
                finally
                {
                    if (File.Exists(staged))
                    {
                        File.Delete(staged);
                    }
                }
            }

            using var update = connection.CreateCommand();
            update.CommandText = """
                UPDATE run_artifacts SET relative_path = $path
                WHERE run_id = $run AND step_id = $step AND attempt = $attempt
                  AND slot = $slot;
                """;
            update.Parameters.AddWithValue("$path", to);
            update.Parameters.AddWithValue("$run", runId);
            update.Parameters.AddWithValue("$step", stepId);
            update.Parameters.AddWithValue("$attempt", attempt);
            update.Parameters.AddWithValue("$slot", slot);
            update.ExecuteNonQuery();
        }
    }

    private static bool HashMatches(string path, string artifactId)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(hash, artifactId, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Writes the artifact manifest of one project, atomically.</summary>
    public static void WriteManifest(string databasePath, string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return;
        }

        var directory = ArtifactsDirectory(databasePath, projectId);
        Directory.CreateDirectory(directory);
        var artifacts = new JsonArray();
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString()))
        {
            connection.Open();
            ArtifactSchema.EnsureSlotColumns(connection);
            if (TableExists(connection, "project_artifacts"))
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT a.artifact_id, a.version, a.artifact_type, a.status,
                           a.content_hash, a.run_id, a.step_id, a.attempt,
                           a.created_at,
                           COALESCE(r.media_type, a.media_type),
                           COALESCE(r.byte_length, a.byte_length),
                           COALESCE(r.relative_path, a.relative_path),
                           a.file_name
                    FROM project_artifacts a
                    LEFT JOIN run_artifacts r
                      ON r.run_id = a.run_id AND r.step_id = a.step_id
                     AND r.attempt = a.attempt AND r.slot = a.slot
                    WHERE a.project_id = $project
                      AND NOT (a.producer_kind = 'report_generation' AND a.status = 'pending')
                    ORDER BY a.artifact_id, a.version;
                    """;
                command.Parameters.AddWithValue("$project", projectId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    artifacts.Add(new JsonObject
                    {
                        ["artifactId"] = reader.GetString(0),
                        ["version"] = reader.GetInt32(1),
                        ["artifactType"] = reader.GetString(2),
                        ["status"] = reader.GetString(3),
                        ["contentHash"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                        ["runId"] = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                        ["stepId"] = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                        ["attempt"] = reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
                        ["createdAt"] = reader.GetString(8),
                        ["mediaType"] = reader.IsDBNull(9)
                            ? "application/octet-stream"
                            : reader.GetString(9),
                        ["byteLength"] = reader.IsDBNull(10) ? 0 : reader.GetInt64(10),
                        ["file"] = !reader.IsDBNull(12)
                            ? reader.GetString(12)
                            : reader.IsDBNull(11)
                                ? null
                                : Path.GetFileName(reader.GetString(11)),
                    });
                }
            }
        }

        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString()))
        {
            connection.Open();
            if (TableExists(connection, "project_uploads"))
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT artifact_id, file_name, media_type, byte_length,
                           relative_path, created_at
                    FROM project_uploads
                    WHERE project_id = $project
                    ORDER BY created_at, artifact_id;
                    """;
                command.Parameters.AddWithValue("$project", projectId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    artifacts.Add(new JsonObject
                    {
                        ["artifactId"] = reader.GetString(0),
                        ["version"] = 1,
                        ["artifactType"] = "upload",
                        ["status"] = "draft",
                        ["contentHash"] = reader.GetString(0),
                        ["runId"] = string.Empty,
                        ["stepId"] = string.Empty,
                        ["attempt"] = 0,
                        ["createdAt"] = reader.GetString(5),
                        ["mediaType"] = reader.GetString(2),
                        ["byteLength"] = reader.GetInt64(3),
                        ["file"] = reader.GetString(1),
                    });
                }
            }
        }

        var manifest = new JsonObject
        {
            ["format"] = "storyforge-project-artifacts",
            ["version"] = 1,
            ["projectId"] = projectId,
            ["generatedAt"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["artifacts"] = artifacts,
        };
        var path = Path.Combine(directory, "manifest.json");
        // A unique temporary name lets two runs finish without a write clash.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(
            temporary,
            manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Writes the manifest of every project, for a migration pass.</summary>
    public static void WriteAllManifests(string databasePath, IEnumerable<string> projectIds)
    {
        foreach (var projectId in projectIds)
        {
            WriteManifest(databasePath, projectId);
        }
    }

    /// <summary>
    /// True when an id can be one directory name below <c>projects/</c>.
    /// Generated ids and the legacy id pass; an archive cannot inject a path.
    /// </summary>
    public static bool IsSafeProjectId(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId) || projectId.Length > 128)
        {
            return false;
        }

        if (!char.IsAsciiLetterOrDigit(projectId[0]))
        {
            return false;
        }

        return projectId.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    }

    /// <summary>True when a relative path stays below the data directory.</summary>
    public static bool IsUnderData(string dataDirectory, string path)
    {
        var root = Path.GetFullPath(dataDirectory);
        var full = Path.GetFullPath(path);
        return full.StartsWith(
            root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Copies a directory tree and overwrites files with the same name.</summary>
    public static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }
}
