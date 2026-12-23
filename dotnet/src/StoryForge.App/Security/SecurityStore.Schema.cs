using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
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
}
