using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    public UserRecord CreateUserAccount(
        string displayName,
        string loginName,
        string salt,
        string hash)
    {
        var cleanName = displayName.Trim();
        var cleanLogin = loginName.Trim();
        var userId = $"user_{Guid.NewGuid():N}";
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            try
            {
                using (var ownerName = connection.CreateCommand())
                {
                    ownerName.Transaction = transaction;
                    ownerName.CommandText = "SELECT name FROM owners WHERE id = 1;";
                    if (ownerName.ExecuteScalar() is string reserved
                        && string.Equals(reserved, cleanLogin, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException(
                            "That login name is reserved for the installation owner.",
                            nameof(loginName));
                    }
                }

                using (var insertUser = connection.CreateCommand())
                {
                    insertUser.Transaction = transaction;
                    insertUser.CommandText = """
                        INSERT INTO users (user_id, display_name, status, created_at)
                        VALUES ($id, $name, 'active', $now);
                        """;
                    Add(insertUser, "$id", userId);
                    Add(insertUser, "$name", cleanName);
                    Add(insertUser, "$now", now);
                    insertUser.ExecuteNonQuery();
                }

                using (var insertLogin = connection.CreateCommand())
                {
                    insertLogin.Transaction = transaction;
                    insertLogin.CommandText = """
                        INSERT INTO user_logins (user_id, login_name, salt, hash, created_at, updated_at)
                        VALUES ($id, $login, $salt, $hash, $now, $now);
                        """;
                    Add(insertLogin, "$id", userId);
                    Add(insertLogin, "$login", cleanLogin);
                    Add(insertLogin, "$salt", salt);
                    Add(insertLogin, "$hash", hash);
                    Add(insertLogin, "$now", now);
                    insertLogin.ExecuteNonQuery();
                }

                transaction.Commit();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                transaction.Rollback();
                throw new ArgumentException(
                    "A user with that login name already exists.",
                    nameof(loginName),
                    exception);
            }

            return new UserRecord(userId, cleanName, "active", nowValue, null);
        }
    }

    public UserLoginRecord? FindUserLogin(string loginName)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT u.user_id, u.display_name, u.status, l.login_name, l.salt, l.hash
                FROM users u
                JOIN user_logins l ON l.user_id = u.user_id
                WHERE l.login_name = $login COLLATE NOCASE;
                """;
            Add(command, "$login", loginName.Trim());
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new UserLoginRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5))
                : null;
        }
    }

    public UserRecord? GetUserById(string userId) => GetUser(userId);

    public UserLoginRecord? FindUserLoginByUserId(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT u.user_id, u.display_name, u.status, l.login_name, l.salt, l.hash
                FROM users u
                JOIN user_logins l ON l.user_id = u.user_id
                WHERE u.user_id = $id;
                """;
            Add(command, "$id", userId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new UserLoginRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5))
                : null;
        }
    }

    public void ChangeUserPassword(
        string userId,
        string salt,
        string hash,
        string? keepIdHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE user_logins
                    SET salt = $salt, hash = $hash, updated_at = $now
                    WHERE user_id = $user;
                    """;
                Add(update, "$salt", salt);
                Add(update, "$hash", hash);
                Add(update, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(update, "$user", userId);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new KeyNotFoundException($"User '{userId}' was not found.");
                }
            }

            using (var revoke = connection.CreateCommand())
            {
                revoke.Transaction = transaction;
                revoke.CommandText = """
                    UPDATE sessions SET revoked_at = $now
                    WHERE user_id = $user AND revoked_at IS NULL
                      AND ($keep IS NULL OR id_hash <> $keep);
                    """;
                Add(revoke, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(revoke, "$user", userId);
                Add(revoke, "$keep", keepIdHash);
                revoke.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public void RestoreUserCredentials(
        string userId,
        string salt,
        string hash,
        IReadOnlyList<string> activeSessionIdHashes)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE user_logins SET salt = $salt, hash = $hash
                    WHERE user_id = $user;
                    """;
                Add(update, "$salt", salt);
                Add(update, "$hash", hash);
                Add(update, "$user", userId);
                update.ExecuteNonQuery();
            }

            foreach (var id in activeSessionIdHashes)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText =
                    "UPDATE sessions SET revoked_at = NULL WHERE id_hash = $id;";
                Add(restore, "$id", id);
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public string? GetUserLoginName(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return FindLoginName(connection, userId);
        }
    }

    public string? GetUserActiveOrganization(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT organization_id FROM user_active_organizations WHERE user_id = $id;";
            Add(command, "$id", userId);
            return command.ExecuteScalar() as string;
        }
    }

    public void SetUserActiveOrganization(string userId, string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO user_active_organizations (user_id, organization_id, updated_at)
                VALUES ($user, $org, $updated)
                ON CONFLICT(user_id) DO UPDATE SET
                    organization_id = excluded.organization_id,
                    updated_at = excluded.updated_at;
                """;
            Add(command, "$user", userId);
            Add(command, "$org", organizationId);
            Add(command, "$updated", Timestamp(DateTimeOffset.UtcNow));
            command.ExecuteNonQuery();
        }
    }

    private static string? FindLoginName(SqliteConnection connection, string userId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT login_name FROM user_logins WHERE user_id = $id;";
        Add(command, "$id", userId);
        return command.ExecuteScalar() as string;
    }
}
