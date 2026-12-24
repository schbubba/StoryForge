using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Security;

/// <summary>
/// Failed login or pairing limiter shared through <c>rate-limits.db</c>.
/// Five failures in one minute lock the key for one minute. The database stores
/// only a hash of the key, so raw addresses are not kept there.
/// </summary>
internal sealed class LoginLimiter
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly string _connection;
    private readonly string _scope;
    private readonly Func<DateTimeOffset> _clock;

    public LoginLimiter(
        string dataDirectory,
        string scope,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(Path.GetFullPath(dataDirectory), "rate-limits.db");
        _connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        _scope = scope;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS limiter_state (
                    scope TEXT NOT NULL,
                    key_hash TEXT NOT NULL,
                    failures TEXT NOT NULL,
                    locked_until TEXT NULL,
                    PRIMARY KEY (scope, key_hash)
                );
                """;
            command.ExecuteNonQuery();
        }

        HostPermissions.RestrictFile(path);
    }

    public bool IsLocked(string key)
    {
        var hash = KeyHash(key);
        var now = _clock();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var lockedUntil = ReadLockedUntil(connection, transaction, hash);
            if (lockedUntil is null)
            {
                transaction.Commit();
                return false;
            }

            if (lockedUntil > now)
            {
                transaction.Commit();
                return true;
            }

            DeleteRow(connection, transaction, hash);
            transaction.Commit();
            return false;
        }
    }

    public void Fail(string key)
    {
        var hash = KeyHash(key);
        var now = _clock();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var (failures, lockedUntil) = ReadState(connection, transaction, hash);
            if (lockedUntil is not null && lockedUntil > now)
            {
                transaction.Commit();
                return;
            }

            var recent = failures
                .Where(value => value >= now - FailureWindow)
                .ToList();
            recent.Add(now);
            var nextLock = recent.Count >= MaxFailures
                ? now.Add(LockDuration)
                : (DateTimeOffset?)null;
            var remaining = nextLock is null
                ? recent.Select(value => value.ToString("O", CultureInfo.InvariantCulture)).ToArray()
                : [];
            WriteState(connection, transaction, hash, remaining, nextLock);
            transaction.Commit();
        }
    }

    public void Succeed(string key)
    {
        var hash = KeyHash(key);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            DeleteRow(connection, transaction, hash);
            transaction.Commit();
        }
    }

    internal int FailureCount(string key)
    {
        var hash = KeyHash(key);
        var now = _clock();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var (failures, _) = ReadState(connection, transaction, hash);
            transaction.Commit();
            return failures.Count(value => value >= now - FailureWindow);
        }
    }

    /// <summary>Clear every limiter key; used by owner reset and local recovery.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM limiter_state";
            command.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        using var timeout = connection.CreateCommand();
        timeout.CommandText = "PRAGMA busy_timeout = 5000";
        timeout.ExecuteNonQuery();
        return connection;
    }

    private DateTimeOffset? ReadLockedUntil(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string hash)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT locked_until FROM limiter_state WHERE scope = $scope AND key_hash = $hash";
        command.Parameters.AddWithValue("$scope", _scope);
        command.Parameters.AddWithValue("$hash", hash);
        var value = command.ExecuteScalar() as string;
        return ParseTime(value);
    }

    private (List<DateTimeOffset> Failures, DateTimeOffset? LockedUntil) ReadState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string hash)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT failures, locked_until FROM limiter_state WHERE scope = $scope AND key_hash = $hash";
        command.Parameters.AddWithValue("$scope", _scope);
        command.Parameters.AddWithValue("$hash", hash);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return ([], null);
        }

        var failures = new List<DateTimeOffset>();
        try
        {
            foreach (var item in JsonSerializer.Deserialize<string[]>(
                         reader.GetString(0)) ?? [])
            {
                if (DateTimeOffset.TryParse(
                        item,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var parsed))
                {
                    failures.Add(parsed);
                }
            }
        }
        catch (JsonException)
        {
            failures.Clear();
        }

        return (failures, ParseTime(reader.IsDBNull(1) ? null : reader.GetString(1)));
    }

    private void WriteState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string hash,
        string[] failures,
        DateTimeOffset? lockedUntil)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO limiter_state (scope, key_hash, failures, locked_until)
            VALUES ($scope, $hash, $failures, $locked)
            ON CONFLICT(scope, key_hash) DO UPDATE SET
                failures = excluded.failures,
                locked_until = excluded.locked_until
            """;
        command.Parameters.AddWithValue("$scope", _scope);
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$failures", JsonSerializer.Serialize(failures));
        command.Parameters.AddWithValue(
            "$locked",
            lockedUntil is null
                ? DBNull.Value
                : lockedUntil.Value.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private void DeleteRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string hash)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "DELETE FROM limiter_state WHERE scope = $scope AND key_hash = $hash";
        command.Parameters.AddWithValue("$scope", _scope);
        command.Parameters.AddWithValue("$hash", hash);
        command.ExecuteNonQuery();
    }

    private static DateTimeOffset? ParseTime(string? value) =>
        value is not null
        && DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : null;

    private static string KeyHash(string key) =>
        Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
