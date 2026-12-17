using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// Connection and project grant metadata in app.db. No secret value or secret
/// reference target is stored here; rows hold only an opaque secret_ref name.
/// </summary>
internal sealed class ConnectionStore
{
    private readonly string _connection;
    private readonly object _gate = new();

    public ConnectionStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connection = new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS service_connections (
                    connection_id TEXT PRIMARY KEY,
                    owner_user_id TEXT NULL,
                    service_kind TEXT NOT NULL,
                    label TEXT NOT NULL,
                    account_label TEXT NULL,
                    auth_scheme TEXT NOT NULL,
                    public_config_json TEXT NOT NULL,
                    secret_ref TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    verified_at TEXT NULL,
                    verification_json TEXT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS service_connections_secret_ref
                    ON service_connections (secret_ref);
                CREATE TABLE IF NOT EXISTS project_connection_grants (
                    grant_id TEXT PRIMARY KEY,
                    project_id TEXT NOT NULL,
                    connection_id TEXT NOT NULL,
                    service_kind TEXT NOT NULL,
                    operations_json TEXT NOT NULL,
                    granted_by_user_id TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS active_project_connection_grant
                    ON project_connection_grants (project_id, connection_id)
                    WHERE revoked_at IS NULL;
                CREATE INDEX IF NOT EXISTS project_connection_grants_project
                    ON project_connection_grants (project_id);
                CREATE TABLE IF NOT EXISTS project_connection_defaults (
                    project_id TEXT NOT NULL,
                    service_kind TEXT NOT NULL,
                    connection_id TEXT NOT NULL,
                    PRIMARY KEY (project_id, service_kind)
                );
                CREATE INDEX IF NOT EXISTS project_connection_defaults_connection
                    ON project_connection_defaults (connection_id);
                """;
            command.ExecuteNonQuery();
            EnsureColumn(connection, "service_connections", "verification_json", "TEXT NULL");
        }
    }

    public IReadOnlyList<ConnectionRecord> ListConnections()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT connection_id, owner_user_id, service_kind, label,
                    account_label, auth_scheme, public_config_json, secret_ref,
                    status, created_at, updated_at, verified_at, verification_json
                FROM service_connections
                ORDER BY CASE WHEN owner_user_id IS NULL THEN 0 ELSE 1 END,
                    created_at, connection_id
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<ConnectionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadConnection(reader));
            }

            return rows;
        }
    }

    public ConnectionRecord? FindConnection(string connectionId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT connection_id, owner_user_id, service_kind, label,
                    account_label, auth_scheme, public_config_json, secret_ref,
                    status, created_at, updated_at, verified_at, verification_json
                FROM service_connections WHERE connection_id = $id
                """;
            Add(command, "$id", connectionId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadConnection(reader) : null;
        }
    }

    public void CreateUserConnection(ConnectionRecord record)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO service_connections (
                    connection_id, owner_user_id, service_kind, label,
                    account_label, auth_scheme, public_config_json, secret_ref,
                    status, created_at, updated_at, verified_at, verification_json)
                VALUES ($id, $owner, $kind, $label, $account, $auth, $config,
                    $secret_ref, $status, $created, $updated, $verified,
                    $verification)
                """;
            AddConnection(command, record);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Add or refresh one installation-owned default connection. Existing
    /// metadata keeps its created timestamp; no secret is copied.
    /// </summary>
    public void UpsertInstallationDefault(ConnectionRecord record)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO service_connections (
                    connection_id, owner_user_id, service_kind, label,
                    account_label, auth_scheme, public_config_json, secret_ref,
                    status, created_at, updated_at, verified_at, verification_json)
                VALUES ($id, NULL, $kind, $label, $account, $auth, $config,
                    $secret_ref, $status, $created, $updated, $verified, NULL)
                ON CONFLICT(connection_id) DO UPDATE SET
                    service_kind = excluded.service_kind,
                    label = excluded.label,
                    account_label = excluded.account_label,
                    auth_scheme = excluded.auth_scheme,
                    public_config_json = excluded.public_config_json,
                    secret_ref = excluded.secret_ref,
                    status = excluded.status,
                    updated_at = excluded.updated_at,
                    verified_at = excluded.verified_at,
                    verification_json = excluded.verification_json
                WHERE service_connections.owner_user_id IS NULL
                """;
            Add(command, "$id", record.ConnectionId);
            Add(command, "$kind", record.ServiceKind);
            Add(command, "$label", record.Label);
            Add(command, "$account", record.AccountLabel);
            Add(command, "$auth", record.AuthScheme);
            Add(command, "$config", record.PublicConfigJson);
            Add(command, "$secret_ref", record.SecretRef);
            Add(command, "$status", record.Status);
            Add(command, "$created", record.CreatedAt);
            Add(command, "$updated", record.UpdatedAt);
            Add(command, "$verified", record.VerifiedAt);
            command.ExecuteNonQuery();
            using (var clearMismatch = connection.CreateCommand())
            {
                clearMismatch.Transaction = transaction;
                clearMismatch.CommandText = """
                    DELETE FROM project_connection_defaults
                    WHERE connection_id = $id AND service_kind != $kind
                    """;
                Add(clearMismatch, "$id", record.ConnectionId);
                Add(clearMismatch, "$kind", record.ServiceKind);
                clearMismatch.ExecuteNonQuery();
            }

            if (record.Status == "disabled")
            {
                RevokeConnectionGrants(
                    connection,
                    transaction,
                    record.ConnectionId,
                    record.UpdatedAt);
            }

            transaction.Commit();
        }
    }

    public bool DisableInstallationDefault(string connectionId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE service_connections
                SET status = 'disabled', updated_at = $now
                WHERE connection_id = $id AND owner_user_id IS NULL
                    AND status != 'disabled'
                """;
            Add(update, "$now", now);
            Add(update, "$id", connectionId);
            var changed = update.ExecuteNonQuery() > 0;
            if (changed)
            {
                RevokeConnectionGrants(connection, transaction, connectionId, now);
            }

            transaction.Commit();
            return changed;
        }
    }

    public ConnectionRecord? UpdateUserConnection(
        string connectionId,
        string label,
        string? accountLabel,
        string status,
        string publicConfigJson,
        DateTimeOffset updatedAt,
        bool revokeGrants)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE service_connections
                SET label = $label, account_label = $account,
                    status = $status, public_config_json = $config,
                    updated_at = $updated
                WHERE connection_id = $id AND owner_user_id IS NOT NULL
                """;
            Add(update, "$label", label);
            Add(update, "$account", accountLabel);
            Add(update, "$status", status);
            Add(update, "$config", publicConfigJson);
            Add(update, "$updated", updatedAt);
            Add(update, "$id", connectionId);
            if (update.ExecuteNonQuery() == 0)
            {
                return null;
            }

            if (revokeGrants)
            {
                RevokeConnectionGrants(connection, transaction, connectionId, updatedAt);
            }
            else if (status == "disabled")
            {
                ClearConnectionDefaults(connection, transaction, connectionId);
            }

            transaction.Commit();
            return FindConnection(connectionId);
        }
    }

    public ConnectionRecord? RecordVerification(
        string connectionId,
        bool passed,
        DateTimeOffset checkedAt,
        string verificationJson,
        DateTimeOffset updatedAt)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var update = connection.CreateCommand();
            update.CommandText = """
                UPDATE service_connections
                SET verification_json = $verification,
                    verified_at = CASE WHEN $passed = 1 THEN $checked ELSE verified_at END,
                    updated_at = $updated
                WHERE connection_id = $id AND owner_user_id IS NOT NULL
                """;
            Add(update, "$verification", verificationJson);
            Add(update, "$passed", passed ? 1 : 0);
            Add(update, "$checked", checkedAt);
            Add(update, "$updated", updatedAt);
            Add(update, "$id", connectionId);
            return update.ExecuteNonQuery() > 0 ? FindConnection(connectionId) : null;
        }
    }

    public bool DisableUserConnection(string connectionId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE service_connections
                SET status = 'disabled', updated_at = $now
                WHERE connection_id = $id AND owner_user_id IS NOT NULL
                """;
            Add(update, "$now", now);
            Add(update, "$id", connectionId);
            var changed = update.ExecuteNonQuery() > 0;
            if (changed)
            {
                RevokeConnectionGrants(connection, transaction, connectionId, now);
            }

            transaction.Commit();
            return changed;
        }
    }

    public IReadOnlyList<ConnectionGrantRecord> ListActiveGrants(string projectId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT grant_id, project_id, connection_id, service_kind,
                    operations_json, granted_by_user_id, created_at, revoked_at
                FROM project_connection_grants
                WHERE project_id = $project AND revoked_at IS NULL
                ORDER BY created_at, grant_id
                """;
            Add(command, "$project", projectId);
            using var reader = command.ExecuteReader();
            var rows = new List<ConnectionGrantRecord>();
            while (reader.Read())
            {
                rows.Add(ReadGrant(reader));
            }

            return rows;
        }
    }

    public ConnectionGrantRecord? FindActiveGrant(string projectId, string connectionId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT grant_id, project_id, connection_id, service_kind,
                    operations_json, granted_by_user_id, created_at, revoked_at
                FROM project_connection_grants
                WHERE project_id = $project AND connection_id = $connection
                    AND revoked_at IS NULL
                """;
            Add(command, "$project", projectId);
            Add(command, "$connection", connectionId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadGrant(reader) : null;
        }
    }

    public IReadOnlyList<ConnectionDefaultRecord> ListDefaults(string projectId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT project_id, service_kind, connection_id
                FROM project_connection_defaults
                WHERE project_id = $project
                ORDER BY service_kind
                """;
            Add(command, "$project", projectId);
            using var reader = command.ExecuteReader();
            var rows = new List<ConnectionDefaultRecord>();
            while (reader.Read())
            {
                rows.Add(ReadDefault(reader));
            }

            return rows;
        }
    }

    public ConnectionDefaultRecord? FindDefault(string projectId, string serviceKind)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT project_id, service_kind, connection_id
                FROM project_connection_defaults
                WHERE project_id = $project AND service_kind = $kind
                """;
            Add(command, "$project", projectId);
            Add(command, "$kind", serviceKind);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadDefault(reader) : null;
        }
    }

    public ConnectionGrantRecord UpsertGrant(
        string projectId,
        string connectionId,
        string serviceKind,
        IReadOnlyList<string> operations,
        string grantedByUserId,
        DateTimeOffset now,
        bool? isDefault = null)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var operationsJson = JsonSerializer.Serialize(operations);
            using var find = connection.CreateCommand();
            find.Transaction = transaction;
            find.CommandText = """
                SELECT grant_id, created_at FROM project_connection_grants
                WHERE project_id = $project AND connection_id = $connection
                    AND revoked_at IS NULL
                """;
            Add(find, "$project", projectId);
            Add(find, "$connection", connectionId);
            string? existingId = null;
            DateTimeOffset? existingCreated = null;
            using (var reader = find.ExecuteReader())
            {
                if (reader.Read())
                {
                    existingId = reader.GetString(0);
                    existingCreated = Parse(reader.GetString(1));
                }
            }

            ConnectionGrantRecord record;
            if (existingId is not null)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE project_connection_grants
                    SET service_kind = $kind, operations_json = $operations,
                        granted_by_user_id = $granted
                    WHERE grant_id = $id
                    """;
                Add(update, "$kind", serviceKind);
                Add(update, "$operations", operationsJson);
                Add(update, "$granted", grantedByUserId);
                Add(update, "$id", existingId);
                update.ExecuteNonQuery();
                record = new ConnectionGrantRecord(
                    existingId,
                    projectId,
                    connectionId,
                    serviceKind,
                    operations,
                    grantedByUserId,
                    existingCreated ?? now,
                    null);
            }
            else
            {
                var grantId = "grant_" + Convert.ToHexString(
                    RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO project_connection_grants (
                        grant_id, project_id, connection_id, service_kind,
                        operations_json, granted_by_user_id, created_at)
                    VALUES ($id, $project, $connection, $kind, $operations,
                        $granted, $created)
                    """;
                Add(insert, "$id", grantId);
                Add(insert, "$project", projectId);
                Add(insert, "$connection", connectionId);
                Add(insert, "$kind", serviceKind);
                Add(insert, "$operations", operationsJson);
                Add(insert, "$granted", grantedByUserId);
                Add(insert, "$created", now);
                insert.ExecuteNonQuery();
                record = new ConnectionGrantRecord(
                    grantId,
                    projectId,
                    connectionId,
                    serviceKind,
                    operations,
                    grantedByUserId,
                    now,
                    null);
            }

            if (isDefault is true)
            {
                EnsureDefaultAllowed(
                    connection,
                    transaction,
                    projectId,
                    connectionId,
                    serviceKind);
                using var set = connection.CreateCommand();
                set.Transaction = transaction;
                set.CommandText = """
                    INSERT INTO project_connection_defaults (
                        project_id, service_kind, connection_id)
                    VALUES ($project, $kind, $connection)
                    ON CONFLICT(project_id, service_kind) DO UPDATE SET
                        connection_id = excluded.connection_id
                    """;
                Add(set, "$project", projectId);
                Add(set, "$kind", serviceKind);
                Add(set, "$connection", connectionId);
                set.ExecuteNonQuery();
            }
            else if (isDefault is false)
            {
                using var clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = """
                    DELETE FROM project_connection_defaults
                    WHERE project_id = $project AND service_kind = $kind
                        AND connection_id = $connection
                    """;
                Add(clear, "$project", projectId);
                Add(clear, "$kind", serviceKind);
                Add(clear, "$connection", connectionId);
                clear.ExecuteNonQuery();
            }

            transaction.Commit();
            return record;
        }
    }

    public bool RevokeGrant(string projectId, string connectionId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE project_connection_grants SET revoked_at = $now
                WHERE project_id = $project AND connection_id = $connection
                    AND revoked_at IS NULL
                """;
            Add(command, "$now", now);
            Add(command, "$project", projectId);
            Add(command, "$connection", connectionId);
            var changed = command.ExecuteNonQuery() > 0;
            if (changed)
            {
                using var clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = """
                    DELETE FROM project_connection_defaults
                    WHERE project_id = $project AND connection_id = $connection
                    """;
                Add(clear, "$project", projectId);
                Add(clear, "$connection", connectionId);
                clear.ExecuteNonQuery();
            }

            transaction.Commit();
            return changed;
        }
    }

    private static void EnsureDefaultAllowed(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string connectionId,
        string serviceKind)
    {
        string? actualKind = null;
        string? status = null;
        using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT service_kind, status FROM service_connections
                WHERE connection_id = $id
                """;
            Add(find, "$id", connectionId);
            using var reader = find.ExecuteReader();
            if (reader.Read())
            {
                actualKind = reader.GetString(0);
                status = reader.GetString(1);
            }
        }

        if (actualKind is null)
        {
            throw new ConnectionException(
                404,
                $"Connection '{connectionId}' was not found.");
        }

        if (!string.Equals(actualKind, serviceKind, StringComparison.Ordinal))
        {
            throw new ConnectionException(
                400,
                $"Connection '{connectionId}' has service kind '{actualKind}', not '{serviceKind}'.");
        }

        if (!string.Equals(status, "active", StringComparison.Ordinal))
        {
            throw new ConnectionException(
                400,
                $"Connection '{connectionId}' is disabled.");
        }

        using var grant = connection.CreateCommand();
        grant.Transaction = transaction;
        grant.CommandText = """
            SELECT COUNT(*) FROM project_connection_grants
            WHERE project_id = $project AND connection_id = $connection
                AND service_kind = $kind AND revoked_at IS NULL
            """;
        Add(grant, "$project", projectId);
        Add(grant, "$connection", connectionId);
        Add(grant, "$kind", serviceKind);
        if (Convert.ToInt64(grant.ExecuteScalar()) == 0)
        {
            throw new ConnectionException(
                400,
                $"Project '{projectId}' has no active grant for connection '{connectionId}'.");
        }
    }

    private static void ClearConnectionDefaults(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string connectionId)
    {
        using var clear = connection.CreateCommand();
        clear.Transaction = transaction;
        clear.CommandText = """
            DELETE FROM project_connection_defaults WHERE connection_id = $id
            """;
        Add(clear, "$id", connectionId);
        clear.ExecuteNonQuery();
    }

    private static void RevokeConnectionGrants(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string connectionId,
        DateTimeOffset now)
    {
        using var revoke = connection.CreateCommand();
        revoke.Transaction = transaction;
        revoke.CommandText = """
            UPDATE project_connection_grants SET revoked_at = $now
            WHERE connection_id = $id AND revoked_at IS NULL
            """;
        Add(revoke, "$now", now);
        Add(revoke, "$id", connectionId);
        revoke.ExecuteNonQuery();
        ClearConnectionDefaults(connection, transaction, connectionId);
    }

    private static void AddConnection(SqliteCommand command, ConnectionRecord record)
    {
        Add(command, "$id", record.ConnectionId);
        Add(command, "$owner", record.OwnerUserId);
        Add(command, "$kind", record.ServiceKind);
        Add(command, "$label", record.Label);
        Add(command, "$account", record.AccountLabel);
        Add(command, "$auth", record.AuthScheme);
        Add(command, "$config", record.PublicConfigJson);
        Add(command, "$secret_ref", record.SecretRef);
        Add(command, "$status", record.Status);
        Add(command, "$created", record.CreatedAt);
        Add(command, "$updated", record.UpdatedAt);
        Add(command, "$verified", record.VerifiedAt);
        Add(command, "$verification", record.VerificationJson);
    }

    private static void EnsureColumn(
        SqliteConnection connection,
        string table,
        string column,
        string definition)
    {
        var exists = false;
        using (var info = connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table})";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.Ordinal))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (exists)
        {
            return;
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    private static ConnectionRecord ReadConnection(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            Parse(reader.GetString(9)),
            Parse(reader.GetString(10)),
            reader.IsDBNull(11) ? null : Parse(reader.GetString(11)),
            reader.IsDBNull(12) ? null : reader.GetString(12));

    private static ConnectionGrantRecord ReadGrant(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            JsonSerializer.Deserialize<string[]>(reader.GetString(4)) ?? [],
            reader.GetString(5),
            Parse(reader.GetString(6)),
            reader.IsDBNull(7) ? null : Parse(reader.GetString(7)));

    private static ConnectionDefaultRecord ReadDefault(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2));

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        return connection;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static void Add(SqliteCommand command, string name, DateTimeOffset value) =>
        command.Parameters.AddWithValue(name, value.ToUniversalTime().ToString("O"));

    private static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
