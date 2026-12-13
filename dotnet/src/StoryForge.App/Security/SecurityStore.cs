using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Security;

internal sealed record OwnerRecord(string Name, string Salt, string Hash);

internal sealed record SessionRecord(
    string IdHash,
    string Actor,
    string[] Scopes,
    string? CsrfHash,
    string Kind,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt);

internal sealed record TokenRecord(
    string TokenId,
    string Name,
    string Prefix,
    string[] Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt);

internal sealed record PairingCodeRecord(
    string CodeHash,
    string[] Scopes,
    string DeviceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt);

/// <summary>The security tables. It holds hashes only; raw secrets never land here.</summary>
internal sealed class SecurityStore
{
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
                CREATE TABLE IF NOT EXISTS owners (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    name TEXT NOT NULL,
                    salt TEXT NOT NULL,
                    hash TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS sessions (
                    id_hash TEXT PRIMARY KEY,
                    actor TEXT NOT NULL,
                    scopes TEXT NOT NULL,
                    csrf_hash TEXT NULL,
                    kind TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    revoked_at TEXT NULL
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
                    revoked_at TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS pairing_codes (
                    code_hash TEXT PRIMARY KEY,
                    scopes TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    used_at TEXT NULL
                );
                """;
            command.ExecuteNonQuery();
            EnsureTokenColumns(connection);
        }
    }

    /// <summary>
    /// Add the token columns an older database does not have. The rows keep a
    /// null expiry, so a token issued before this change does not expire.
    /// </summary>
    private static void EnsureTokenColumns(SqliteConnection connection)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info(api_tokens)";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                existing.Add(reader.GetString(1));
            }
        }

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
            command.CommandText = "SELECT name, salt, hash FROM owners WHERE id = 1";
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new OwnerRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2))
                : null;
        }
    }

    public void CreateOwner(string name, string salt, string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO owners (id, name, salt, hash, created_at)
                VALUES (1, $name, $salt, $hash, $created)
                """;
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$salt", salt);
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$created", Now());
            command.ExecuteNonQuery();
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
    /// Remove the security state so setup can run again. The run database and
    /// artifacts are separate files and are not touched.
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
                """;
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void CreateSession(SessionRecord session)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO sessions (id_hash, actor, scopes, csrf_hash, kind, created_at, expires_at)
                VALUES ($id, $actor, $scopes, $csrf, $kind, $created, $expires)
                """;
            Add(command, "$id", session.IdHash);
            Add(command, "$actor", session.Actor);
            Add(command, "$scopes", string.Join(' ', session.Scopes));
            Add(command, "$csrf", session.CsrfHash);
            Add(command, "$kind", session.Kind);
            Add(command, "$created", session.CreatedAt);
            Add(command, "$expires", session.ExpiresAt);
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
                SELECT id_hash, actor, scopes, csrf_hash, kind, created_at, expires_at, revoked_at
                FROM sessions WHERE id_hash = $id
                """;
            Add(command, "$id", idHash);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var session = new SessionRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                Parse(reader.GetString(5)),
                Parse(reader.GetString(6)),
                reader.IsDBNull(7) ? null : Parse(reader.GetString(7)));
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
                SELECT id_hash, actor, scopes, csrf_hash, kind, created_at, expires_at, revoked_at
                FROM sessions WHERE kind = 'device' ORDER BY created_at DESC
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<SessionRecord>();
            while (reader.Read())
            {
                rows.Add(new SessionRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetString(4),
                    Parse(reader.GetString(5)),
                    Parse(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : Parse(reader.GetString(7))));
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
                    (token_id, name, prefix, hash, scopes, created_at, expires_at)
                VALUES ($id, $name, $prefix, $hash, $scopes, $created, $expires)
                """;
            Add(command, "$id", token.TokenId);
            Add(command, "$name", token.Name);
            Add(command, "$prefix", token.Prefix);
            Add(command, "$hash", hash);
            Add(command, "$scopes", string.Join(' ', token.Scopes));
            Add(command, "$created", token.CreatedAt);
            Add(command, "$expires", token.ExpiresAt);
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
                    last_used_at, revoked_at
                FROM api_tokens WHERE hash = $hash
                """;
            Add(command, "$hash", hash);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new TokenRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    Parse(reader.GetString(4)),
                    reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
                    reader.IsDBNull(6) ? null : Parse(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : Parse(reader.GetString(7)))
                : null;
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
                    last_used_at, revoked_at
                FROM api_tokens ORDER BY created_at DESC
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<TokenRecord>();
            while (reader.Read())
            {
                rows.Add(new TokenRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    Parse(reader.GetString(4)),
                    reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
                    reader.IsDBNull(6) ? null : Parse(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : Parse(reader.GetString(7))));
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
                INSERT INTO pairing_codes (code_hash, scopes, device_name, created_at, expires_at)
                VALUES ($hash, $scopes, $device, $created, $expires)
                """;
            Add(command, "$hash", code.CodeHash);
            Add(command, "$scopes", string.Join(' ', code.Scopes));
            Add(command, "$device", code.DeviceName);
            Add(command, "$created", code.CreatedAt);
            Add(command, "$expires", code.ExpiresAt);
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
                SELECT code_hash, scopes, device_name, created_at, expires_at, used_at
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
                reader.IsDBNull(5) ? null : Parse(reader.GetString(5)));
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

    private static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
