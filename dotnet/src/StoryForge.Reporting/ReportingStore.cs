using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

/// <summary>
/// The only writer of reporting.db. It owns report definitions, templates,
/// generation jobs, bounded canonical snapshots and provenance references.
/// It never writes generated document bytes or artifacts.
/// </summary>
public sealed partial class ReportingStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "reporting_foundation",
            """
            CREATE TABLE IF NOT EXISTS report_definitions (
                organization_id TEXT NOT NULL,
                report_key TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, report_key)
            );
            CREATE TABLE IF NOT EXISTS report_definition_versions (
                organization_id TEXT NOT NULL,
                report_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                status TEXT NOT NULL CHECK (status IN ('draft', 'published', 'archived')),
                definition_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, report_key, version)
            );
            CREATE INDEX IF NOT EXISTS report_definition_versions_org_status
                ON report_definition_versions (organization_id, report_key, status, version);
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_draft_insert
            BEFORE INSERT ON report_definition_versions
            WHEN NEW.status <> 'draft' OR NEW.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'new report definition versions must start as drafts');
            END;
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_published_immutable
            BEFORE UPDATE OF organization_id, report_key, version, definition_json
            ON report_definition_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report definition version is immutable');
            END;
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_no_draft_rollback
            BEFORE UPDATE OF status ON report_definition_versions
            WHEN NEW.status = 'draft' AND OLD.status <> 'draft'
            BEGIN
                SELECT RAISE(ABORT, 'published report definition version cannot return to draft');
            END;
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_published_delete
            BEFORE DELETE ON report_definition_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report definition version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS report_templates (
                organization_id TEXT NOT NULL,
                template_key TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, template_key)
            );
            CREATE TABLE IF NOT EXISTS report_template_versions (
                organization_id TEXT NOT NULL,
                template_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                status TEXT NOT NULL CHECK (status IN ('draft', 'published', 'archived')),
                template_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, template_key, version)
            );
            CREATE INDEX IF NOT EXISTS report_template_versions_org_status
                ON report_template_versions (organization_id, template_key, status, version);
            CREATE TRIGGER IF NOT EXISTS report_template_versions_draft_insert
            BEFORE INSERT ON report_template_versions
            WHEN NEW.status <> 'draft' OR NEW.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'new report template versions must start as drafts');
            END;
            CREATE TRIGGER IF NOT EXISTS report_template_versions_published_immutable
            BEFORE UPDATE OF organization_id, template_key, version, template_json
            ON report_template_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report template version is immutable');
            END;
            CREATE TRIGGER IF NOT EXISTS report_template_versions_no_draft_rollback
            BEFORE UPDATE OF status ON report_template_versions
            WHEN NEW.status = 'draft' AND OLD.status <> 'draft'
            BEGIN
                SELECT RAISE(ABORT, 'published report template version cannot return to draft');
            END;
            CREATE TRIGGER IF NOT EXISTS report_template_versions_published_delete
            BEFORE DELETE ON report_template_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report template version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS report_generation_jobs (
                organization_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                project_id TEXT NULL,
                report_key TEXT NOT NULL,
                definition_version INTEGER NOT NULL CHECK (definition_version > 0),
                template_key TEXT NOT NULL,
                template_version INTEGER NOT NULL CHECK (template_version > 0),
                format TEXT NOT NULL CHECK (format IN ('xlsx', 'docx', 'pdf')),
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                review_policy TEXT NOT NULL
                    CHECK (review_policy IN ('none', 'artifact_review_required')),
                state TEXT NOT NULL
                    CHECK (state IN ('queued', 'running', 'completed', 'failed', 'cancelled')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                max_attempts INTEGER NOT NULL CHECK (max_attempts BETWEEN 1 AND 5),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NULL,
                error_code TEXT NULL,
                cancellation_requested INTEGER NOT NULL DEFAULT 0
                    CHECK (cancellation_requested IN (0, 1)),
                renderer_id TEXT NULL,
                renderer_version TEXT NULL,
                output_artifact_id TEXT NULL,
                output_artifact_version INTEGER NULL,
                output_sha256 TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                started_at TEXT NULL,
                completed_at TEXT NULL,
                terminal_at TEXT NULL,
                snapshot_expires_at TEXT NULL,
                snapshot_expired INTEGER NOT NULL DEFAULT 0
                    CHECK (snapshot_expired IN (0, 1)),
                PRIMARY KEY (organization_id, generation_id),
                UNIQUE (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS report_generation_jobs_org_state
                ON report_generation_jobs (organization_id, state, created_at, generation_id);
            CREATE INDEX IF NOT EXISTS report_generation_jobs_lease
                ON report_generation_jobs (
                    organization_id, state, lease_expires_at, next_attempt_at);

            CREATE TABLE IF NOT EXISTS report_snapshots (
                organization_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                snapshot_id TEXT NOT NULL,
                snapshot_bytes BLOB NOT NULL,
                byte_length INTEGER NOT NULL CHECK (byte_length > 0),
                sha256 TEXT NOT NULL,
                highest_sensitivity TEXT NOT NULL
                    CHECK (highest_sensitivity IN ('public', 'internal', 'confidential')),
                created_at TEXT NOT NULL,
                expires_at TEXT NULL,
                deleted_at TEXT NULL,
                expired INTEGER NOT NULL DEFAULT 0 CHECK (expired IN (0, 1)),
                PRIMARY KEY (organization_id, generation_id),
                UNIQUE (organization_id, snapshot_id)
            );
            CREATE INDEX IF NOT EXISTS report_snapshots_expiry
                ON report_snapshots (expired, expires_at, organization_id, generation_id);

            CREATE TABLE IF NOT EXISTS report_source_references (
                organization_id TEXT NOT NULL,
                reference_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                source_version TEXT NULL,
                source_hash TEXT NULL,
                binding_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, reference_id)
            );
            CREATE INDEX IF NOT EXISTS report_source_references_generation
                ON report_source_references (
                    organization_id, generation_id, created_at, reference_id);
            """),
        new(
            2,
            "reporting_branding_and_project_overrides",
            """
            CREATE TABLE IF NOT EXISTS report_branding (
                organization_id TEXT PRIMARY KEY,
                branding_json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS report_project_template_overrides (
                organization_id TEXT NOT NULL,
                project_id TEXT NOT NULL,
                template_key TEXT NOT NULL,
                template_version INTEGER NOT NULL CHECK (template_version > 0),
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, project_id)
            );
            """),
        new(
            3,
            "reporting_generation_requests",
            """
            ALTER TABLE report_generation_jobs
                ADD COLUMN row_version INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE IF NOT EXISTS report_generation_requests (
                organization_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                initiator_type TEXT NOT NULL,
                initiator_id TEXT NOT NULL,
                initiator_name TEXT NOT NULL,
                initiator_organization_id TEXT NULL,
                parameters_json TEXT NOT NULL,
                as_of TEXT NOT NULL,
                time_zone TEXT NOT NULL,
                locale TEXT NOT NULL,
                request_kind TEXT NOT NULL
                    CHECK (request_kind IN ('generate', 'refresh', 'regenerate')),
                previous_generation_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, generation_id)
            );
            CREATE INDEX IF NOT EXISTS report_generation_requests_previous
                ON report_generation_requests (
                    organization_id, previous_generation_id);
            """),
        new(
            4,
            "reporting_generation_audit_outbox",
            """
            CREATE TABLE IF NOT EXISTS report_generation_audit_outbox (
                organization_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                action TEXT NOT NULL,
                outcome TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, event_id)
            );
            CREATE INDEX IF NOT EXISTS report_generation_audit_outbox_pending
                ON report_generation_audit_outbox (
                    created_at, organization_id, event_id);
            """),
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _connectionString;
    private readonly object _gate = new();
    private readonly ReportLimits _limits;

    public ReportingStore(string databasePath, ReportLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _limits = ValidateLimits(limits ?? ReportLimits.Default);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public int SchemaVersion => Migrations[^1].Version;

    public ReportLimits Limits => _limits;

    /// <summary>Runs ordered additive migrations once per database file.</summary>
    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode = WAL;";
                pragma.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        applied_at TEXT NOT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            var applied = AppliedVersions(connection, transaction);
            foreach (var migration in Migrations)
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                using (var migrate = connection.CreateCommand())
                {
                    migrate.Transaction = transaction;
                    migrate.CommandText = migration.Sql;
                    migrate.ExecuteNonQuery();
                }

                using var record = connection.CreateCommand();
                record.Transaction = transaction;
                record.CommandText =
                    """
                    INSERT INTO schema_migrations (version, name, applied_at)
                    VALUES ($version, $name, $applied);
                    """;
                Add(record, "$version", migration.Version);
                Add(record, "$name", migration.Name);
                Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<ReportingMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<ReportingMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new ReportingMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    ParseTimestamp(reader.GetString(2))));
            }

            return rows;
        }
    }

    private static ReportLimits ValidateLimits(ReportLimits limits)
    {
        if (limits.MaxSnapshotBytes <= 0
            || limits.MaxSnapshotBytes > ReportingLimits.MaxSnapshotBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                "MaxSnapshotBytes must be between 1 and the approved 16 MB cap.");
        }

        if (limits.SnapshotRetentionDays <= 0
            || limits.SnapshotRetentionDays > ReportingLimits.SnapshotRetentionDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                "SnapshotRetentionDays must be between 1 and the approved 30 day cap.");
        }

        return limits;
    }

    private static HashSet<int> AppliedVersions(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        var versions = new HashSet<int>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128
            || organizationId.Any(char.IsControl))
        {
            throw new ArgumentException(
                "organizationId is invalid.",
                nameof(organizationId));
        }
    }

    private static void RequireOptionalId(string? value, string field)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        if (value.Length > 128 || value.Any(char.IsControl))
        {
            throw new ArgumentException($"{field} is invalid.", field);
        }
    }

    private static void RequireIdempotencyKey(string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 128
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "idempotencyKey has an unsupported character.",
                nameof(value));
        }
    }

    private static string RequireFingerprint(string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 256 || value.Any(char.IsControl))
        {
            throw new ArgumentException(
                "requestFingerprint is invalid.",
                nameof(value));
        }

        return value;
    }

    private static string RequireSafeText(string? value, int maxLength, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > maxLength
            || value.Any(char.IsControl)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException($"{field} is invalid.", field);
        }

        return value;
    }

    private static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.Length != 64
            || value.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new ReportingValidationException(
                "A SHA-256 value must contain 64 hexadecimal characters.",
                "report.hash.invalid");
        }

        return value.ToLowerInvariant();
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string? Timestamp(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
