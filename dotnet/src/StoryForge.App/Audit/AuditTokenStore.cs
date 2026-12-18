using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

/// <summary>Hashed service tokens for the audit API, separated by role.</summary>
internal sealed class AuditTokenStore
{
    private readonly string _connectionString;
    private readonly object _gate = new();

    public AuditTokenStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS audit_service_tokens (
                    token_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    role TEXT NOT NULL,
                    token_hash TEXT NOT NULL UNIQUE,
                    created_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                """;
            command.ExecuteNonQuery();
        }
    }

    public (string TokenId, string Token) Create(string name, string role)
    {
        if (!AuditContract.Roles.Contains(role, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown audit service role.", nameof(role));
        }

        var tokenId = "sft_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8))
            .ToLowerInvariant();
        var token = "sfa_" + Base64Url(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO audit_service_tokens
                    (token_id, name, role, token_hash, created_at)
                VALUES ($id, $name, $role, $hash, $created)
                """;
            command.Parameters.AddWithValue("$id", tokenId);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$role", role);
            command.Parameters.AddWithValue("$hash", Hash(token));
            command.Parameters.AddWithValue(
                "$created",
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }

        return (tokenId, token);
    }

    public AuditTokenIdentity? Authenticate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var hash = Hash(token.Trim());
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, name, role
                FROM audit_service_tokens
                WHERE token_hash = $hash AND revoked_at IS NULL
                """;
            command.Parameters.AddWithValue("$hash", hash);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new AuditTokenIdentity(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2))
                : null;
        }
    }

    public AuditTokenIdentity? Find(string tokenId, string token)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, name, role, token_hash
                FROM audit_service_tokens
                WHERE token_id = $id AND revoked_at IS NULL
                """;
            command.Parameters.AddWithValue("$id", tokenId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var stored = reader.GetString(3);
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(stored),
                Encoding.UTF8.GetBytes(Hash(token)))
                ? new AuditTokenIdentity(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2))
                : null;
        }
    }

    public void RevokeByName(string name)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE audit_service_tokens
                SET revoked_at = $now
                WHERE name = $name AND revoked_at IS NULL
                """;
            command.Parameters.AddWithValue(
                "$now",
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$name", name);
            command.ExecuteNonQuery();
        }
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))
            .ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000";
        pragma.ExecuteNonQuery();
        HostPermissions.RestrictFile(new SqliteConnectionStringBuilder(
            _connectionString).DataSource!);
        return connection;
    }
}
