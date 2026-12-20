using Microsoft.Data.Sqlite;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    private static void InitializeOAuth(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS oauth_authorization_codes (
                code_hash TEXT PRIMARY KEY,
                client_id TEXT NOT NULL,
                redirect_uri TEXT NOT NULL,
                user_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                scopes TEXT NOT NULL,
                code_challenge TEXT NOT NULL,
                resource TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                used_at TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS oauth_mcp_tokens (
                token_id TEXT PRIMARY KEY,
                token_hash TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                prefix TEXT NOT NULL,
                client_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                scopes TEXT NOT NULL,
                audience TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                last_used_at TEXT NULL,
                revoked_at TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS mcp_delegations (
                delegation_id TEXT PRIMARY KEY,
                delegation_hash TEXT NOT NULL UNIQUE,
                mcp_token_id TEXT NOT NULL,
                actor TEXT NOT NULL,
                user_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                scopes TEXT NOT NULL,
                audience TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                revoked_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_mcp_tokens_hash ON oauth_mcp_tokens (token_hash);
            CREATE INDEX IF NOT EXISTS idx_mcp_tokens_expires ON oauth_mcp_tokens (expires_at);
            CREATE INDEX IF NOT EXISTS idx_mcp_delegations_hash ON mcp_delegations (delegation_hash);
            CREATE INDEX IF NOT EXISTS idx_mcp_delegations_token ON mcp_delegations (mcp_token_id);
            CREATE INDEX IF NOT EXISTS idx_mcp_delegations_expires ON mcp_delegations (expires_at);
            CREATE INDEX IF NOT EXISTS idx_oauth_codes_expires ON oauth_authorization_codes (expires_at);
            """;
        command.ExecuteNonQuery();
    }

    private static void ClearOAuth(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM oauth_authorization_codes;
            DELETE FROM oauth_mcp_tokens;
            DELETE FROM mcp_delegations;
            """;
        command.ExecuteNonQuery();
    }

    public void CreateAuthorizationCode(AuthorizationCodeRecord record)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO oauth_authorization_codes
                    (code_hash, client_id, redirect_uri, user_id, organization_id,
                     scopes, code_challenge, resource, created_at, expires_at, used_at)
                VALUES ($hash, $client, $redirect, $user, $org,
                        $scopes, $challenge, $resource, $created, $expires, $used)
                """;
            Add(command, "$hash", record.CodeHash);
            Add(command, "$client", record.ClientId);
            Add(command, "$redirect", record.RedirectUri);
            Add(command, "$user", record.UserId);
            Add(command, "$org", record.OrganizationId);
            Add(command, "$scopes", string.Join(' ', record.Scopes));
            Add(command, "$challenge", record.CodeChallenge);
            Add(command, "$resource", record.Resource);
            Add(command, "$created", record.CreatedAt);
            Add(command, "$expires", record.ExpiresAt);
            Add(command, "$used", record.UsedAt);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Takes an authorization code once. A code is consumed even when a later
    /// validation fails, so a stolen code cannot be retried after a bad PKCE
    /// verifier or redirect mismatch.
    /// </summary>
    public AuthorizationCodeRecord? TakeAuthorizationCode(string codeHash, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var select = connection.CreateCommand();
            select.CommandText = """
                SELECT code_hash, client_id, redirect_uri, user_id, organization_id,
                       scopes, code_challenge, resource, created_at, expires_at, used_at
                FROM oauth_authorization_codes WHERE code_hash = $hash
                """;
            Add(select, "$hash", codeHash);
            AuthorizationCodeRecord? record;
            using (var reader = select.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }

                record = new AuthorizationCodeRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    reader.GetString(6),
                    reader.GetString(7),
                    Parse(reader.GetString(8)),
                    Parse(reader.GetString(9)),
                    reader.IsDBNull(10) ? null : Parse(reader.GetString(10)));
            }

            if (record.UsedAt is not null || record.ExpiresAt <= now)
            {
                return null;
            }

            using var update = connection.CreateCommand();
            update.CommandText =
                "UPDATE oauth_authorization_codes SET used_at = $now "
                + "WHERE code_hash = $hash AND used_at IS NULL";
            Add(update, "$now", now);
            Add(update, "$hash", codeHash);
            return update.ExecuteNonQuery() == 0 ? null : record;
        }
    }

    public void DeleteAuthorizationCode(string codeHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM oauth_authorization_codes WHERE code_hash = $hash";
            Add(command, "$hash", codeHash);
            command.ExecuteNonQuery();
        }
    }

    public void CleanupOAuth(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM oauth_authorization_codes
                WHERE expires_at <= $codes OR (used_at IS NOT NULL AND used_at <= $codes);
                DELETE FROM mcp_delegations
                WHERE expires_at <= $delegations
                   OR (revoked_at IS NOT NULL AND revoked_at <= $delegations);
                DELETE FROM oauth_mcp_tokens
                WHERE expires_at <= $tokens
                   OR (revoked_at IS NOT NULL AND revoked_at <= $tokens);
                """;
            var codes = now.AddHours(-1);
            var delegations = now.AddHours(-1);
            var tokens = now.AddDays(-1);
            Add(command, "$codes", codes);
            Add(command, "$delegations", delegations);
            Add(command, "$tokens", tokens);
            command.ExecuteNonQuery();
        }
    }

    public void CreateMcpToken(McpTokenRecord token, string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO oauth_mcp_tokens
                    (token_id, token_hash, name, prefix, client_id, user_id, organization_id,
                     scopes, audience, created_at, expires_at, last_used_at, revoked_at)
                VALUES ($id, $hash, $name, $prefix, $client, $user, $org,
                        $scopes, $audience, $created, $expires, $used, $revoked)
                """;
            Add(command, "$id", token.TokenId);
            Add(command, "$hash", hash);
            Add(command, "$name", token.Name);
            Add(command, "$prefix", token.Prefix);
            Add(command, "$client", token.ClientId);
            Add(command, "$user", token.UserId);
            Add(command, "$org", token.OrganizationId);
            Add(command, "$scopes", string.Join(' ', token.Scopes));
            Add(command, "$audience", token.Audience);
            Add(command, "$created", token.CreatedAt);
            Add(command, "$expires", token.ExpiresAt);
            Add(command, "$used", token.LastUsedAt);
            Add(command, "$revoked", token.RevokedAt);
            command.ExecuteNonQuery();
        }
    }

    public McpTokenRecord? FindMcpToken(string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, name, prefix, client_id, user_id, organization_id,
                       scopes, audience, created_at, expires_at, last_used_at, revoked_at
                FROM oauth_mcp_tokens WHERE token_hash = $hash
                """;
            Add(command, "$hash", hash);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new McpTokenRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    reader.GetString(7),
                    Parse(reader.GetString(8)),
                    Parse(reader.GetString(9)),
                    reader.IsDBNull(10) ? null : Parse(reader.GetString(10)),
                    reader.IsDBNull(11) ? null : Parse(reader.GetString(11)))
                : null;
        }
    }

    public void DeleteMcpToken(string tokenId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM oauth_mcp_tokens WHERE token_id = $id";
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void MarkMcpTokenUsed(string tokenId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE oauth_mcp_tokens SET last_used_at = $now WHERE token_id = $id";
            Add(command, "$now", now);
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void RevokeMcpToken(string tokenId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE oauth_mcp_tokens SET revoked_at = $now "
                + "WHERE token_id = $id AND revoked_at IS NULL";
            Add(command, "$now", now);
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void RevokeDelegationsForToken(string tokenId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE mcp_delegations SET revoked_at = $now "
                + "WHERE mcp_token_id = $id AND revoked_at IS NULL";
            Add(command, "$now", now);
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void CreateMcpDelegation(McpDelegationRecord delegation, string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO mcp_delegations
                    (delegation_id, delegation_hash, mcp_token_id, actor, user_id, organization_id,
                     scopes, audience, created_at, expires_at, revoked_at)
                VALUES ($id, $hash, $token, $actor, $user, $org,
                        $scopes, $audience, $created, $expires, $revoked)
                """;
            Add(command, "$id", delegation.DelegationId);
            Add(command, "$hash", hash);
            Add(command, "$token", delegation.McpTokenId);
            Add(command, "$actor", delegation.Actor);
            Add(command, "$user", delegation.UserId);
            Add(command, "$org", delegation.OrganizationId);
            Add(command, "$scopes", string.Join(' ', delegation.Scopes));
            Add(command, "$audience", delegation.Audience);
            Add(command, "$created", delegation.CreatedAt);
            Add(command, "$expires", delegation.ExpiresAt);
            Add(command, "$revoked", delegation.RevokedAt);
            command.ExecuteNonQuery();
        }
    }

    public McpDelegationRecord? FindMcpDelegation(string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT delegation_id, mcp_token_id, actor, user_id, organization_id,
                       scopes, audience, created_at, expires_at, revoked_at
                FROM mcp_delegations WHERE delegation_hash = $hash
                """;
            Add(command, "$hash", hash);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new McpDelegationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    reader.GetString(6),
                    Parse(reader.GetString(7)),
                    Parse(reader.GetString(8)),
                    reader.IsDBNull(9) ? null : Parse(reader.GetString(9)))
                : null;
        }
    }

    public void RevokeMcpDelegation(string delegationId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE mcp_delegations SET revoked_at = $now "
                + "WHERE delegation_id = $id AND revoked_at IS NULL";
            Add(command, "$now", now);
            Add(command, "$id", delegationId);
            command.ExecuteNonQuery();
        }
    }
}
