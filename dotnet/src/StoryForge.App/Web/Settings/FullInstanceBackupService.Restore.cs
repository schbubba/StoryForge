using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    /// <summary>
    /// Restores one encrypted full-instance archive into an absent or empty
    /// data directory. Validation completes in a sibling staging directory
    /// before anything is committed, so a failed restore leaves the target
    /// untouched. This never restores over a live data directory.
    /// </summary>
    public static FullBackupRestoreResultDto Restore(
        string archivePath,
        string dataDirectory,
        string? passphraseFile = null,
        BackupPolicy? policy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var policyToUse = (policy ?? BackupPolicy.FromEnvironment()).Validate();
        var passphrase = policyToUse.ResolvePassphrase(passphraseFile);
        var sourcePath = Path.GetFullPath(archivePath);
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                "The full-instance backup file was not found.",
                sourcePath);
        }

        var destination = Path.GetFullPath(dataDirectory);
        if (File.Exists(destination))
        {
            throw new IOException(
                "The restore destination exists and is not a directory. "
                + "Choose an empty data directory.");
        }

        if (Directory.Exists(destination)
            && Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new InvalidOperationException(
                "The restore destination is not empty. Stop the host and move "
                + "the live data directory aside before restoring.");
        }

        var parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException(
                "The restore destination has no parent directory.");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(
            parent,
            $".storyforge-restore-{Guid.NewGuid():N}");
        HostPermissions.RestrictDirectory(staging);
        var payload = Path.Combine(staging, "payload");
        byte[]? plaintext = null;
        try
        {
            var archiveBytes = File.ReadAllBytes(sourcePath);
            plaintext = DecryptArchive(archiveBytes, passphrase);
            if (plaintext.LongLength > int.MaxValue)
            {
                throw new InvalidDataException("The backup archive is too large.");
            }

            Directory.CreateDirectory(payload);
            ExtractSafely(plaintext, payload);
            var manifest = ValidatePayload(payload, out var auditReport, out var auditValid);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                if (Directory.EnumerateFileSystemEntries(destination).Any())
                {
                    throw new InvalidOperationException(
                        "The restore destination is not empty. Stop the host and "
                        + "move the live data directory aside before restoring.");
                }

                Directory.Delete(destination);
            }

            Directory.Move(payload, destination);
            HostPermissions.RestrictDirectory(destination);
            RestrictTree(destination);
            return new FullBackupRestoreResultDto(
                manifest.Files.Count,
                auditValid,
                auditReport?.EventsChecked ?? 0);
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            TryDeleteDirectory(staging);
        }
    }

    private static void ExtractSafely(byte[] zipBytes, string payload)
    {
        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var root = Path.GetFullPath(payload);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.EndsWith('/'))
            {
                continue;
            }

            if (name.StartsWith('/')
                || name.Contains('\0')
                || Path.IsPathRooted(name)
                || name.Split('/').Any(segment => segment == ".."))
            {
                throw new InvalidDataException(
                    "The backup archive contains a path outside the restore directory.");
            }

            var target = Path.GetFullPath(
                Path.Combine(payload, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException(
                    "The backup archive contains a path outside the restore directory.");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new InvalidDataException(
                    "The backup archive contains duplicate paths.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(
                target,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            input.CopyTo(output);
        }
    }

    private static FullBackupManifest ValidatePayload(
        string payload,
        out AuditIntegrityReport? auditReport,
        out bool auditValid)
    {
        auditReport = null;
        auditValid = true;
        var manifestPath = Path.Combine(payload, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidDataException(
                "The backup archive has no manifest file.");
        }

        FullBackupManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<FullBackupManifest>(
                    File.ReadAllText(manifestPath),
                    Json)
                ?? throw new InvalidDataException("The backup manifest is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The backup manifest is not valid JSON.", exception);
        }

        if (!string.Equals(manifest.Format, FormatName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"The backup format '{manifest.Format}' is not a full-instance backup.");
        }

        if (manifest.Version != FormatVersion)
        {
            throw new InvalidDataException(
                $"The full-instance backup version {manifest.Version} is not supported; "
                + $"this host reads version {FormatVersion}.");
        }

        if (manifest.Files is null)
        {
            throw new InvalidDataException("The backup manifest has no file list.");
        }

        var root = Path.GetFullPath(payload);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Path)
                || file.Path.Contains('\\')
                || file.Path.StartsWith('/')
                || Path.IsPathRooted(file.Path)
                || file.Path.Split('/').Any(segment => segment is ".." or "." or ""))
            {
                throw new InvalidDataException(
                    "The backup manifest contains an unsafe file path.");
            }

            if (!expected.Add(file.Path))
            {
                throw new InvalidDataException(
                    "The backup manifest contains a duplicate file path.");
            }

            var path = Path.GetFullPath(
                Path.Combine(payload, file.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException(
                    "The backup manifest contains a path outside the payload.");
            }

            if (!File.Exists(path))
            {
                throw new InvalidDataException(
                    $"The backup is missing the file '{file.Path}'.");
            }

            var info = new FileInfo(path);
            if (info.Length != file.Size)
            {
                throw new InvalidDataException(
                    $"The backup file '{file.Path}' has an unexpected size.");
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"The backup file '{file.Path}' failed its SHA-256 check.");
            }
        }

        var actualFiles = Directory
            .EnumerateFiles(payload, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(payload, path).Replace('\\', '/'))
            .Where(relative => relative != ManifestFileName)
            .ToHashSet(StringComparer.Ordinal);
        if (!actualFiles.SetEquals(expected))
        {
            throw new InvalidDataException(
                "The backup files do not match the manifest file list.");
        }

        foreach (var database in expected.Where(path => !path.Contains('/')
                     && SnapshotDatabases.Contains(path, StringComparer.OrdinalIgnoreCase)))
        {
            var path = Path.Combine(payload, database);
            if (database.Equals("audit.db", StringComparison.OrdinalIgnoreCase))
            {
                auditReport = AuditIntegrityVerifier.VerifyFile(path);
                if (!auditReport.Valid)
                {
                    throw new InvalidDataException(
                        "The restored audit database failed integrity verification: "
                        + auditReport.Failure);
                }

                if (manifest.Audit is null
                    || !manifest.Audit.Valid
                    || manifest.Audit.EventsChecked != auditReport.EventsChecked)
                {
                    throw new InvalidDataException(
                        "The audit summary in the backup manifest does not match the audit database.");
                }

                auditValid = true;
            }
            else
            {
                CheckDatabaseIntegrity(path, database);
            }
        }

        if (manifest.Audit is { Valid: false })
        {
            throw new InvalidDataException("The backup manifest audit summary is invalid.");
        }

        VerifyOrganizationReferences(payload);
        return manifest;
    }

    /// <summary>
    /// Verifies that every restored project and calendar row still points at an
    /// organization in the restored security database, so a backup cannot mix
    /// records into an unknown ownership scope. Older databases without these
    /// tables are skipped.
    /// </summary>
    private static void VerifyOrganizationReferences(string payload)
    {
        var referencedOrganizationIds = new HashSet<string>(StringComparer.Ordinal);
        AddProjectOrganizationIds(payload, referencedOrganizationIds);
        AddCalendarOrganizationIds(payload, referencedOrganizationIds);
        VerifyCalendarReferences(payload);
        if (referencedOrganizationIds.Count == 0)
        {
            return;
        }

        var appPath = Path.Combine(payload, "app.db");
        var organizations = new HashSet<string>(StringComparer.Ordinal);
        if (File.Exists(appPath))
        {
            using var app = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = appPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            app.Open();
            if (TableExists(app, "organizations"))
            {
                using var command = app.CreateCommand();
                command.CommandText = "SELECT organization_id FROM organizations;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        organizations.Add(reader.GetString(0));
                    }
                }
            }
        }

        if (referencedOrganizationIds.Any(id => !organizations.Contains(id)))
        {
            throw new InvalidDataException(
                "The restored data contains records whose organization is missing.");
        }
    }

    private static void VerifyCalendarReferences(string payload)
    {
        var calendarPath = Path.Combine(payload, CalendarDatabaseName);
        if (!File.Exists(calendarPath))
        {
            return;
        }

        using var calendar = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = calendarPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        calendar.Open();
        if (!TableExists(calendar, "platform_calendars"))
        {
            return;
        }

        VerifyProjectCalendarReferences(payload, calendar);
        if (TableExists(calendar, "platform_events"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_events e
                WHERE NOT EXISTS (
                    SELECT 1 FROM platform_calendars c
                    WHERE c.organization_id = e.organization_id
                      AND c.calendar_id = e.calendar_id);
                """,
                "The restored calendar data contains an event whose calendar is missing.");
            foreach (var table in new[]
                     {
                         "platform_event_occurrences",
                         "platform_event_participants",
                         "platform_event_reminders",
                     })
            {
                if (!TableExists(calendar, table))
                {
                    continue;
                }

                EnsureNoOrphanRows(
                    calendar,
                    $"""
                    SELECT COUNT(*) FROM {table} child
                    WHERE NOT EXISTS (
                        SELECT 1 FROM platform_events e
                        WHERE e.organization_id = child.organization_id
                          AND e.event_id = child.event_id);
                    """,
                    "The restored calendar data contains event children whose event is missing.");
            }
        }

        if (TableExists(calendar, "platform_connections")
            && TableExists(calendar, "platform_sync_bindings"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_bindings b
                WHERE NOT EXISTS (
                    SELECT 1 FROM platform_calendars c
                    WHERE c.organization_id = b.organization_id
                      AND c.calendar_id = b.calendar_id)
                  OR NOT EXISTS (
                    SELECT 1 FROM platform_connections k
                    WHERE k.organization_id = b.organization_id
                      AND k.connection_id = b.connection_id);
                """,
                "The restored calendar data contains a sync binding whose calendar or connection is missing.");
        }

        if (TableExists(calendar, "platform_events")
            && TableExists(calendar, "platform_sync_bindings")
            && TableExists(calendar, "platform_sync_mappings"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_mappings m
                WHERE m.local_tombstone_at IS NULL AND m.external_tombstone_at IS NULL
                  AND (NOT EXISTS (
                        SELECT 1 FROM platform_sync_bindings b
                        WHERE b.organization_id = m.organization_id
                          AND b.binding_id = m.binding_id)
                    OR NOT EXISTS (
                        SELECT 1 FROM platform_events e
                        WHERE e.organization_id = m.organization_id
                          AND e.event_id = m.event_id));
                """,
                "The restored calendar data contains a sync mapping whose binding or event is missing.");
        }

        if (TableExists(calendar, "platform_events")
            && TableExists(calendar, "platform_sync_bindings")
            && TableExists(calendar, "platform_sync_conflicts"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_conflicts f
                WHERE f.state = 'open'
                  AND (NOT EXISTS (
                        SELECT 1 FROM platform_sync_bindings b
                        WHERE b.organization_id = f.organization_id
                          AND b.binding_id = f.binding_id)
                    OR NOT EXISTS (
                        SELECT 1 FROM platform_events e
                        WHERE e.organization_id = f.organization_id
                          AND e.event_id = f.event_id));
                """,
                "The restored calendar data contains an open sync conflict whose binding or event is missing.");
        }

        if (TableExists(calendar, "platform_events")
            && TableExists(calendar, "platform_sync_bindings")
            && TableExists(calendar, "platform_sync_outbox"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_outbox o
                WHERE NOT EXISTS (
                    SELECT 1 FROM platform_sync_bindings b
                    WHERE b.organization_id = o.organization_id
                      AND b.binding_id = o.binding_id)
                  OR NOT EXISTS (
                    SELECT 1 FROM platform_events e
                    WHERE e.organization_id = o.organization_id
                      AND e.event_id = o.event_id);
                """,
                "The restored calendar data contains a sync outbox item whose binding or event is missing.");
        }
    }

    private static void VerifyProjectCalendarReferences(
        string payload,
        SqliteConnection calendar)
    {
        if (!ColumnExists(calendar, "platform_calendars", "scope")
            || !ColumnExists(calendar, "platform_calendars", "project_id"))
        {
            return;
        }

        var references = new List<(string OrganizationId, string ProjectId)>();
        using (var command = calendar.CreateCommand())
        {
            command.CommandText = """
                SELECT organization_id, project_id FROM platform_calendars
                WHERE scope = 'project'
                  AND project_id IS NOT NULL AND trim(project_id) != '';
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                references.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        if (references.Count == 0)
        {
            return;
        }

        var projects = new Dictionary<string, string?>(StringComparer.Ordinal);
        var runsPath = Path.Combine(payload, "runs.db");
        if (File.Exists(runsPath))
        {
            using var runs = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = runsPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            runs.Open();
            if (TableExists(runs, "projects") && ColumnExists(runs, "projects", "project_id"))
            {
                var hasOrganization = ColumnExists(runs, "projects", "organization_id");
                using var command = runs.CreateCommand();
                command.CommandText = hasOrganization
                    ? "SELECT project_id, organization_id FROM projects;"
                    : "SELECT project_id, NULL FROM projects;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        projects[reader.GetString(0)] = reader.IsDBNull(1)
                            ? null
                            : reader.GetString(1);
                    }
                }
            }
        }

        foreach (var (organizationId, projectId) in references)
        {
            if (!projects.TryGetValue(projectId, out var projectOrganizationId))
            {
                throw new InvalidDataException(
                    "The restored calendar contains a project calendar whose project is missing.");
            }

            var ownerOrganizationId = string.IsNullOrWhiteSpace(projectOrganizationId)
                ? OrganizationIds.LocalOrganization
                : projectOrganizationId;
            if (!string.Equals(ownerOrganizationId, organizationId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The restored calendar contains a project calendar whose project is outside its organization.");
            }
        }
    }

    private static void EnsureNoOrphanRows(
        SqliteConnection calendar,
        string sql,
        string message)
    {
        using var command = calendar.CreateCommand();
        command.CommandText = sql;
        if (Convert.ToInt64(command.ExecuteScalar()) != 0)
        {
            throw new InvalidDataException(message);
        }
    }

    private static void AddProjectOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var runsPath = Path.Combine(payload, "runs.db");
        if (!File.Exists(runsPath))
        {
            return;
        }

        using var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = runsPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        runs.Open();
        if (!TableExists(runs, "projects")
            || !ColumnExists(runs, "projects", "organization_id"))
        {
            return;
        }

        using var command = runs.CreateCommand();
        command.CommandText =
            "SELECT DISTINCT organization_id FROM projects "
            + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            organizationIds.Add(reader.GetString(0));
        }
    }

    private static void AddCalendarOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var calendarPath = Path.Combine(payload, CalendarDatabaseName);
        if (!File.Exists(calendarPath))
        {
            return;
        }

        using var calendar = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = calendarPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        calendar.Open();
        foreach (var table in CalendarOrganizationTables)
        {
            if (!TableExists(calendar, table)
                || !ColumnExists(calendar, table, "organization_id"))
            {
                continue;
            }

            using var command = calendar.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM {table} "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static readonly string[] CalendarOrganizationTables =
    [
        "platform_calendars",
        "platform_events",
        "platform_event_occurrences",
        "platform_event_participants",
        "platform_event_reminders",
        "platform_feeds",
        "platform_connections",
        "platform_sync_bindings",
        "platform_sync_mappings",
        "platform_sync_conflicts",
        "platform_sync_outbox",
    ];

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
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

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
