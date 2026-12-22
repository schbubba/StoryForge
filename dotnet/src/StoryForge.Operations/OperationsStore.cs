using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record OperationsMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);

public sealed record OperationsIdempotencyRecord(
    string OrganizationId,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string? ResponseContentType,
    string? ResponseLocation,
    string? ResponseBody,
    string? ResourceId,
    DateTimeOffset CreatedAt);

/// <summary>
/// The only writer of operations.db. Connections stay private so every migration,
/// read and write goes through this store and carries an organization scope.
/// </summary>
public sealed class OperationsStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "operations_foundation",
            """
            CREATE TABLE IF NOT EXISTS operations_idempotency_keys (
                organization_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                response_status INTEGER NOT NULL,
                response_content_type TEXT NULL,
                response_location TEXT NULL,
                response_body TEXT NULL,
                resource_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS operations_idempotency_keys_created_at
                ON operations_idempotency_keys (created_at);
            """),
    ];

    private readonly string _connectionString;
    private readonly object _gate = new();

    public OperationsStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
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

    /// <summary>
    /// Runs ordered, additive SQLite migrations. Each version is recorded once,
    /// so repeated startup is idempotent and leaves existing data intact.
    /// </summary>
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
                create.CommandText = """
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

                using (var record = connection.CreateCommand())
                {
                    record.Transaction = transaction;
                    record.CommandText = """
                        INSERT INTO schema_migrations (version, name, applied_at)
                        VALUES ($version, $name, $applied);
                        """;
                    Add(record, "$version", migration.Version);
                    Add(record, "$name", migration.Name);
                    Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                    record.ExecuteNonQuery();
                }
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<OperationsMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<OperationsMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new OperationsMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    DateTimeOffset.Parse(
                        reader.GetString(2),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind)));
            }

            return rows;
        }
    }

    public bool TryGetIdempotency(
        string organizationId,
        string idempotencyKey,
        out OperationsIdempotencyRecord record)
    {
        RequireScope(organizationId, idempotencyKey);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, idempotency_key, request_fingerprint,
                       response_status, response_content_type, response_location,
                       response_body, resource_id, created_at
                FROM operations_idempotency_keys
                WHERE organization_id = $organization AND idempotency_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", idempotencyKey);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                record = null!;
                return false;
            }

            record = new OperationsIdempotencyRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                ParseTimestamp(reader.GetString(8)));
            return true;
        }
    }

    public void SaveIdempotency(OperationsIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RequireScope(record.OrganizationId, record.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RequestFingerprint);
        ArgumentOutOfRangeException.ThrowIfLessThan(record.ResponseStatus, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(record.ResponseStatus, 599);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO operations_idempotency_keys (
                    organization_id, idempotency_key, request_fingerprint,
                    response_status, response_content_type, response_location,
                    response_body, resource_id, created_at)
                VALUES (
                    $organization, $key, $fingerprint,
                    $status, $content_type, $location,
                    $body, $resource, $created)
                ON CONFLICT(organization_id, idempotency_key) DO UPDATE SET
                    request_fingerprint = excluded.request_fingerprint,
                    response_status = excluded.response_status,
                    response_content_type = excluded.response_content_type,
                    response_location = excluded.response_location,
                    response_body = excluded.response_body,
                    resource_id = excluded.resource_id,
                    created_at = excluded.created_at;
                """;
            Add(command, "$organization", record.OrganizationId);
            Add(command, "$key", record.IdempotencyKey);
            Add(command, "$fingerprint", record.RequestFingerprint);
            Add(command, "$status", record.ResponseStatus);
            Add(command, "$content_type", record.ResponseContentType);
            Add(command, "$location", record.ResponseLocation);
            Add(command, "$body", record.ResponseBody);
            Add(command, "$resource", record.ResourceId);
            Add(command, "$created", Timestamp(record.CreatedAt));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM operations_idempotency_keys
                WHERE organization_id = $organization AND created_at < $cutoff;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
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

    private static void RequireScope(string organizationId, string idempotencyKey)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (idempotencyKey.Length > 128
            || idempotencyKey.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "idempotencyKey has an unsupported character.",
                nameof(idempotencyKey));
        }
    }

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128)
        {
            throw new ArgumentException(
                "organizationId is too long.",
                nameof(organizationId));
        }
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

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
