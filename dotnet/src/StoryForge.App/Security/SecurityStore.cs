using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed record OwnerRecord(
    string Name,
    string Salt,
    string Hash,
    string UserId = UserIds.LocalOwner);

internal sealed record SessionRecord(
    string IdHash,
    string Actor,
    string[] Scopes,
    string? CsrfHash,
    string Kind,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt,
    string UserId = UserIds.LocalOwner,
    string? OrganizationId = null);

internal sealed record TokenRecord(
    string TokenId,
    string Name,
    string Prefix,
    string[] Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt,
    string UserId = UserIds.LocalOwner,
    string? OrganizationId = null);

internal sealed record PairingCodeRecord(
    string CodeHash,
    string[] Scopes,
    string DeviceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt,
    string UserId = UserIds.LocalOwner,
    string? OrganizationId = null);

internal sealed record UserRecord(
    string UserId,
    string DisplayName,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DisabledAt);

internal sealed record UserPreferencesRecord(
    string UserId,
    string PreferencesJson,
    DateTimeOffset? UpdatedAt);

/// <summary>The security tables. It holds hashes only; raw secrets never land here.</summary>
internal sealed partial class SecurityStore
{
    private const string DefaultDisplayName = "Local owner";
    private readonly string _connection;
    private readonly object _gate = new();

    public SecurityStore(string databasePath)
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
                CREATE TABLE IF NOT EXISTS users (
                    user_id TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    disabled_at TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS user_preferences (
                    user_id TEXT PRIMARY KEY,
                    preferences_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS owners (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    name TEXT NOT NULL,
                    salt TEXT NOT NULL,
                    hash TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    user_id TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS sessions (
                    id_hash TEXT PRIMARY KEY,
                    actor TEXT NOT NULL,
                    scopes TEXT NOT NULL,
                    csrf_hash TEXT NULL,
                    kind TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    revoked_at TEXT NULL,
                    user_id TEXT NULL,
                    organization_id TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS api_tokens (
                    token_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    prefix TEXT NOT NULL,
                    hash TEXT NOT NULL UNIQUE,
                    scopes TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NULL,
                    last_used_at TEXT NULL,
                    revoked_at TEXT NULL,
                    user_id TEXT NULL,
                    organization_id TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS pairing_codes (
                    code_hash TEXT PRIMARY KEY,
                    scopes TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    used_at TEXT NULL,
                    user_id TEXT NULL,
                    organization_id TEXT NULL
                );
                """;
            command.ExecuteNonQuery();
            EnsureTokenColumns(connection);
            EnsureUserColumns(connection);
            EnsureCredentialOrganizationColumns(connection);
            EnsureLocalOwner(connection);
            BackfillCredentialUsers(connection);
            InitializeOAuth(connection);
            InitializeRbac(connection);
        }
    }

    /// <summary>
    /// Add the token columns an older database does not have. The rows keep a
    /// null expiry, so a token issued before this change does not expire.
    /// </summary>
    private static void EnsureTokenColumns(SqliteConnection connection)
    {
        var existing = Columns(connection, "api_tokens");
        foreach (var (name, type) in new[]
                 {
                     ("expires_at", "TEXT NULL"),
                     ("last_used_at", "TEXT NULL"),
                 })
        {
            if (existing.Contains(name))
            {
                continue;
            }

            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE api_tokens ADD COLUMN {name} {type}";
            alter.ExecuteNonQuery();
        }
    }

    /// <summary>Add user_id to credential tables an older database does not have.</summary>
    private static void EnsureUserColumns(SqliteConnection connection)
    {
        foreach (var table in new[] { "owners", "sessions", "api_tokens", "pairing_codes" })
        {
            var existing = Columns(connection, table);
            if (existing.Count == 0 || existing.Contains("user_id"))
            {
                continue;
            }

            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN user_id TEXT NULL";
            alter.ExecuteNonQuery();
        }
    }

    /// <summary>Add organization_id to credential tables an older database does not have.</summary>
    private static void EnsureCredentialOrganizationColumns(SqliteConnection connection)
    {
        foreach (var table in new[] { "sessions", "api_tokens", "pairing_codes" })
        {
            var existing = Columns(connection, table);
            if (existing.Count == 0 || existing.Contains("organization_id"))
            {
                continue;
            }

            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN organization_id TEXT NULL";
            alter.ExecuteNonQuery();
        }
    }

    private static HashSet<string> Columns(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    /// <summary>Creates the real local user row and links old credentials to it.</summary>
    private static void EnsureLocalOwner(SqliteConnection connection)
    {
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT OR IGNORE INTO users (user_id, display_name, status, created_at)
                VALUES ($id, $name, 'active', $created)
                """;
            insert.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            insert.Parameters.AddWithValue("$name", DefaultDisplayName);
            insert.Parameters.AddWithValue("$created", Now());
            insert.ExecuteNonQuery();
        }

        using (var name = connection.CreateCommand())
        {
            name.CommandText = """
                UPDATE users
                SET display_name = (SELECT name FROM owners WHERE id = 1)
                WHERE user_id = $id
                  AND display_name = $default
                  AND EXISTS (SELECT 1 FROM owners WHERE id = 1)
                """;
            name.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            name.Parameters.AddWithValue("$default", DefaultDisplayName);
            name.ExecuteNonQuery();
        }

    }

    private static void BackfillCredentialUsers(SqliteConnection connection)
    {
        foreach (var table in new[] { "owners", "sessions", "api_tokens", "pairing_codes" })
        {
            using var update = connection.CreateCommand();
            update.CommandText = $"""
                UPDATE {table} SET user_id = $id
                WHERE user_id IS NULL OR trim(user_id) = ''
                """;
            update.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            update.ExecuteNonQuery();
        }
    }

    public bool HasOwner()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM owners";
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }
    }

    public OwnerRecord? GetOwner()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name, salt, hash, user_id FROM owners WHERE id = 1";
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new OwnerRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    ReadUserId(reader, 3))
                : null;
        }
    }

    public UserRecord? GetUser(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT user_id, display_name, status, created_at, disabled_at
                FROM users WHERE user_id = $id
                """;
            Add(command, "$id", userId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new UserRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    Parse(reader.GetString(3)),
                    reader.IsDBNull(4) ? null : Parse(reader.GetString(4)))
                : null;
        }
    }

    public UserPreferencesRecord GetPreferences(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT preferences_json, updated_at
                FROM user_preferences WHERE user_id = $id
                """;
            Add(command, "$id", userId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new UserPreferencesRecord(
                    userId,
                    reader.GetString(0),
                    Parse(reader.GetString(1)))
                : new UserPreferencesRecord(userId, UserPreferences.Empty.ToJson(), null);
        }
    }

    public UserPreferencesRecord SetPreferences(string userId, string preferencesJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var normalized = UserPreferences.Parse(preferencesJson).ToJson();
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO user_preferences (user_id, preferences_json, updated_at)
                VALUES ($id, $json, $updated)
                ON CONFLICT(user_id) DO UPDATE SET
                    preferences_json = excluded.preferences_json,
                    updated_at = excluded.updated_at
                """;
            Add(command, "$id", userId);
            Add(command, "$json", normalized);
            Add(command, "$updated", now);
            command.ExecuteNonQuery();
        }

        return new UserPreferencesRecord(userId, normalized, now);
    }

    public void CreateOwner(string name, string salt, string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO owners (id, name, salt, hash, created_at, user_id)
                VALUES (1, $name, $salt, $hash, $created, $user)
                """;
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$salt", salt);
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$created", Now());
            command.Parameters.AddWithValue("$user", UserIds.LocalOwner);
            command.ExecuteNonQuery();

            using var user = connection.CreateCommand();
            user.Transaction = transaction;
            user.CommandText = """
                UPDATE users
                SET display_name = $name, status = 'active', disabled_at = NULL
                WHERE user_id = $id
                """;
            user.Parameters.AddWithValue("$name", name);
            user.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            user.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    /// <summary>
    /// Replace the owner hash and revoke every other session in one transaction.
    /// A failure cannot leave the new password with the old sessions still live.
    /// </summary>
    public void ChangeOwnerPassword(string salt, string hash, string? keepIdHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText =
                "UPDATE owners SET salt = $salt, hash = $hash WHERE id = 1";
            Add(update, "$salt", salt);
            Add(update, "$hash", hash);
            update.ExecuteNonQuery();

            using var revoke = connection.CreateCommand();
            revoke.Transaction = transaction;
            revoke.CommandText = """
                UPDATE sessions SET revoked_at = $now
                WHERE revoked_at IS NULL
                  AND ($keep IS NULL OR id_hash <> $keep)
                """;
            Add(revoke, "$now", DateTimeOffset.UtcNow);
            Add(revoke, "$keep", keepIdHash);
            revoke.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    /// <summary>
    /// Remove host access and credential state so setup can run again.
    /// Additional users, organizations, role assignments, agents, agent
    /// instruction revisions, service identities, connection records, project
    /// connection grants and all owner, user, service-identity, API-token,
    /// session and pairing credentials are removed.
    /// The local owner user record, local owner preferences, run database and
    /// artifacts stay. Runtime vault secrets and the separate audit service are
    /// not touched.
    /// </summary>
    public void ResetSecurity()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM owners;
                DELETE FROM sessions;
                DELETE FROM api_tokens;
                DELETE FROM pairing_codes;
                DELETE FROM user_logins;
                DELETE FROM user_preferences WHERE user_id <> $owner;
                DELETE FROM organization_invitations;
                DELETE FROM user_active_organizations;
                DELETE FROM organization_agent_revisions;
                DELETE FROM organization_agents;
                DELETE FROM role_assignments;
                DELETE FROM service_identity_tokens;
                DELETE FROM service_identities;
                DELETE FROM organizations;
                DELETE FROM users WHERE user_id <> $owner;
                UPDATE users
                SET display_name = $default, status = 'active', disabled_at = NULL
                WHERE user_id = $owner;
                """;
            Add(command, "$owner", UserIds.LocalOwner);
            Add(command, "$default", DefaultDisplayName);
            command.ExecuteNonQuery();
            ClearOAuth(connection, transaction);

            foreach (var table in new[]
                     {
                         "project_connection_defaults",
                         "project_connection_grants",
                         "service_connections",
                     })
            {
                if (!TableExists(connection, transaction, table))
                {
                    continue;
                }

                using var clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = $"DELETE FROM {table};";
                clear.ExecuteNonQuery();
            }

            transaction.Commit();
            EnsureLocalOwner(connection);
            InitializeRbac(connection);
        }
    }

    public void CreateSession(SessionRecord session)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO sessions
                    (id_hash, actor, scopes, csrf_hash, kind, created_at, expires_at, user_id, organization_id)
                VALUES ($id, $actor, $scopes, $csrf, $kind, $created, $expires, $user, $org)
                """;
            Add(command, "$id", session.IdHash);
            Add(command, "$actor", session.Actor);
            Add(command, "$scopes", string.Join(' ', session.Scopes));
            Add(command, "$csrf", session.CsrfHash);
            Add(command, "$kind", session.Kind);
            Add(command, "$created", session.CreatedAt);
            Add(command, "$expires", session.ExpiresAt);
            Add(command, "$user", UserId(session.UserId));
            Add(command, "$org", session.OrganizationId);
            command.ExecuteNonQuery();
        }
    }

    public SessionRecord? FindSession(string idHash, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id_hash, actor, scopes, csrf_hash, kind, created_at,
                    expires_at, revoked_at, user_id, organization_id
                FROM sessions WHERE id_hash = $id
                """;
            Add(command, "$id", idHash);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var session = ReadSession(reader);
            return session.RevokedAt is null && session.ExpiresAt > now ? session : null;
        }
    }

    public bool RevokeSession(string idHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE sessions SET revoked_at = $now WHERE id_hash = $id AND revoked_at IS NULL";
            Add(command, "$now", DateTimeOffset.UtcNow);
            Add(command, "$id", idHash);
            return command.ExecuteNonQuery() > 0;
        }
    }

    public IReadOnlyList<SessionRecord> ListDevices()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id_hash, actor, scopes, csrf_hash, kind, created_at,
                    expires_at, revoked_at, user_id, organization_id
                FROM sessions WHERE kind = 'device' ORDER BY created_at DESC
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<SessionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadSession(reader));
            }

            return rows;
        }
    }

    public void CreateToken(TokenRecord token, string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO api_tokens
                    (token_id, name, prefix, hash, scopes, created_at, expires_at, user_id, organization_id)
                VALUES ($id, $name, $prefix, $hash, $scopes, $created, $expires, $user, $org)
                """;
            Add(command, "$id", token.TokenId);
            Add(command, "$name", token.Name);
            Add(command, "$prefix", token.Prefix);
            Add(command, "$hash", hash);
            Add(command, "$scopes", string.Join(' ', token.Scopes));
            Add(command, "$created", token.CreatedAt);
            Add(command, "$expires", token.ExpiresAt);
            Add(command, "$user", UserId(token.UserId));
            Add(command, "$org", token.OrganizationId);
            command.ExecuteNonQuery();
        }
    }

    public TokenRecord? FindToken(string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, name, prefix, scopes, created_at, expires_at,
                    last_used_at, revoked_at, user_id, organization_id
                FROM api_tokens WHERE hash = $hash
                """;
            Add(command, "$hash", hash);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadToken(reader) : null;
        }
    }

    public IReadOnlyList<TokenRecord> ListTokens()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, name, prefix, scopes, created_at, expires_at,
                    last_used_at, revoked_at, user_id, organization_id
                FROM api_tokens ORDER BY created_at DESC
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<TokenRecord>();
            while (reader.Read())
            {
                rows.Add(ReadToken(reader));
            }

            return rows;
        }
    }

    public void MarkTokenUsed(string tokenId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE api_tokens SET last_used_at = $now WHERE token_id = $id";
            Add(command, "$now", now);
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteToken(string tokenId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM api_tokens WHERE token_id = $id";
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreToken(string tokenId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE api_tokens SET revoked_at = NULL WHERE token_id = $id";
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreSession(string idHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE sessions SET revoked_at = NULL WHERE id_hash = $id";
            Add(command, "$id", idHash);
            command.ExecuteNonQuery();
        }
    }

    public void DeletePairingCode(string codeHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM pairing_codes WHERE code_hash = $hash";
            Add(command, "$hash", codeHash);
            command.ExecuteNonQuery();
        }
    }

    public void RestorePairingCode(string codeHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE pairing_codes SET used_at = NULL WHERE code_hash = $hash";
            Add(command, "$hash", codeHash);
            command.ExecuteNonQuery();
        }
    }

    public void RollbackOwnerSetup()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM owners";
            delete.ExecuteNonQuery();
            using var user = connection.CreateCommand();
            user.Transaction = transaction;
            user.CommandText = """
                UPDATE users
                SET display_name = $default, status = 'active', disabled_at = NULL
                WHERE user_id = $id
                """;
            user.Parameters.AddWithValue("$default", DefaultDisplayName);
            user.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            user.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public IReadOnlyList<string> SnapshotActiveSessions()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT id_hash FROM sessions WHERE revoked_at IS NULL";
            using var reader = command.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }

            return ids;
        }
    }

    public void RestoreOwnerCredentials(
        string salt,
        string hash,
        IReadOnlyList<string> activeSessionIdHashes)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    "UPDATE owners SET salt = $salt, hash = $hash WHERE id = 1";
                Add(update, "$salt", salt);
                Add(update, "$hash", hash);
                update.ExecuteNonQuery();
            }

            foreach (var id in activeSessionIdHashes)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText =
                    "UPDATE sessions SET revoked_at = NULL WHERE id_hash = $id";
                Add(restore, "$id", id);
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public bool RevokeToken(string tokenId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE api_tokens SET revoked_at = $now WHERE token_id = $id AND revoked_at IS NULL";
            Add(command, "$now", DateTimeOffset.UtcNow);
            Add(command, "$id", tokenId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    public void CreatePairingCode(PairingCodeRecord code)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO pairing_codes
                    (code_hash, scopes, device_name, created_at, expires_at, user_id, organization_id)
                VALUES ($hash, $scopes, $device, $created, $expires, $user, $org)
                """;
            Add(command, "$hash", code.CodeHash);
            Add(command, "$scopes", string.Join(' ', code.Scopes));
            Add(command, "$device", code.DeviceName);
            Add(command, "$created", code.CreatedAt);
            Add(command, "$expires", code.ExpiresAt);
            Add(command, "$user", UserId(code.UserId));
            Add(command, "$org", code.OrganizationId);
            command.ExecuteNonQuery();
        }
    }

    public PairingCodeRecord? FindPairingCode(string codeHash, DateTimeOffset now, bool use)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT code_hash, scopes, device_name, created_at, expires_at,
                    used_at, user_id, organization_id
                FROM pairing_codes WHERE code_hash = $hash
                """;
            Add(command, "$hash", codeHash);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var record = new PairingCodeRecord(
                reader.GetString(0),
                reader.GetString(1).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                reader.GetString(2),
                Parse(reader.GetString(3)),
                Parse(reader.GetString(4)),
                reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
                ReadUserId(reader, 6),
                ReadOrganizationId(reader, 7));
            if (record.UsedAt is not null || record.ExpiresAt <= now)
            {
                return null;
            }

            if (use)
            {
                reader.Close();
                using var update = connection.CreateCommand();
                update.CommandText =
                    "UPDATE pairing_codes SET used_at = $now WHERE code_hash = $hash AND used_at IS NULL";
                Add(update, "$now", now);
                Add(update, "$hash", codeHash);
                if (update.ExecuteNonQuery() == 0)
                {
                    return null;
                }
            }

            return record;
        }
    }

    private static SessionRecord ReadSession(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2).Split(' ', StringSplitOptions.RemoveEmptyEntries),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.GetString(4),
        Parse(reader.GetString(5)),
        Parse(reader.GetString(6)),
        reader.IsDBNull(7) ? null : Parse(reader.GetString(7)),
        ReadUserId(reader, 8),
        ReadOrganizationId(reader, 9));

    private static TokenRecord ReadToken(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3).Split(' ', StringSplitOptions.RemoveEmptyEntries),
        Parse(reader.GetString(4)),
        reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
        reader.IsDBNull(6) ? null : Parse(reader.GetString(6)),
        reader.IsDBNull(7) ? null : Parse(reader.GetString(7)),
        ReadUserId(reader, 8),
        ReadOrganizationId(reader, 9));

    private static string? ReadOrganizationId(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var value = reader.GetString(ordinal).Trim();
        return value.Length == 0 ? null : value;
    }

    private static string ReadUserId(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return UserIds.LocalOwner;
        }

        var value = reader.GetString(ordinal);
        return string.IsNullOrWhiteSpace(value) ? UserIds.LocalOwner : value;
    }

    private static string UserId(string? value) =>
        string.IsNullOrWhiteSpace(value) ? UserIds.LocalOwner : value.Trim();

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static bool TableExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static void Add(SqliteCommand command, string name, DateTimeOffset value) =>
        command.Parameters.AddWithValue(name, value.ToUniversalTime().ToString("O"));

    private static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
