using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.State;

public sealed record HostedRateLimitDecision(
    bool Allowed,
    int Limit,
    int Remaining,
    int RetryAfterSeconds,
    int RejectedCount,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd);

/// <summary>
/// Shared fixed-window tenant-aware rate limiter. A bucket starts at its first
/// request and counts requests until the window ends, matching the existing
/// host limiter. Buckets are keyed by explicit scope, policy and a hashed
/// principal/route/job partition so tenants can never share a bucket.
/// </summary>
public sealed class HostedRateLimitStore
{
    public const string Table = "hosted_shared_rate_limits";
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    private static readonly Regex PolicyPattern = new(
        "^[a-z0-9][a-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly HostedSharedStateDatabase _database;

    public HostedRateLimitStore(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.RateLimit, environment);
        _database = new HostedSharedStateDatabase(options);
    }

    public async Task<HostedRateLimitDecision> AcquireAsync(
        HostedSharedScope scope,
        string? policy,
        string? partitionKey,
        int limit,
        int windowSeconds,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        if (string.IsNullOrWhiteSpace(policy) || !PolicyPattern.IsMatch(policy))
        {
            throw new HostedDataException(
                "The rate-limit policy must be a bounded lower-case identifier.",
                "rate_limit_policy_invalid");
        }

        if (string.IsNullOrWhiteSpace(partitionKey)
            || partitionKey.Length > 256
            || partitionKey.Any(char.IsControl))
        {
            throw new HostedDataException(
                "The rate-limit partition key must be bounded text.",
                "rate_limit_partition_invalid");
        }

        if (limit is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        if (windowSeconds is < 1 or > 3600)
        {
            throw new ArgumentOutOfRangeException(nameof(windowSeconds));
        }

        var bucketHash = SHA256.HashData(Encoding.UTF8.GetBytes(partitionKey));
        var normalizedNow = now.ToUniversalTime();
        var window = TimeSpan.FromSeconds(windowSeconds);
        var expires = normalizedNow.Add(window).Add(Retention);

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        var lockKey = $"{policy}|{Convert.ToHexString(bucketHash)}";
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                lockKey,
                cancellationToken)
            .ConfigureAwait(false);

        DateTimeOffset windowStart;
        int requestCount;
        int rejectedCount;
        var exists = false;
        await using (var select = HostedSharedStateDatabase.Command(session, """
            SELECT window_start, request_count, rejected_count
            FROM dbo.hosted_shared_rate_limits
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND policy = @policy
              AND bucket_hash = @bucket;
            """))
        {
            HostedIdempotencyStore.AddScope(select, verifiedScope);
            select.Parameters.AddWithValue("@policy", policy);
            select.Parameters.AddWithValue("@bucket", bucketHash);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                exists = true;
                windowStart = reader.GetDateTimeOffset(0);
                requestCount = reader.GetInt32(1);
                rejectedCount = reader.GetInt32(2);
            }
            else
            {
                windowStart = normalizedNow;
                requestCount = 0;
                rejectedCount = 0;
            }
        }

        var windowEnd = windowStart.AddSeconds(windowSeconds);
        bool allowed;
        if (!exists || windowEnd <= normalizedNow)
        {
            windowStart = normalizedNow;
            windowEnd = normalizedNow.Add(window);
            requestCount = 1;
            rejectedCount = 0;
            allowed = true;
            expires = windowEnd.Add(Retention);
            if (exists)
            {
                await using var update = HostedSharedStateDatabase.Command(session, """
                    UPDATE dbo.hosted_shared_rate_limits
                    SET window_start = @start,
                        window_seconds = @seconds,
                        request_count = @count,
                        rejected_count = 0,
                        updated_at = @now,
                        expires_at = @expires
                    WHERE scope_kind = @kind
                      AND scope_id = @scope
                      AND policy = @policy
                      AND bucket_hash = @bucket;
                    """);
                HostedIdempotencyStore.AddScope(update, verifiedScope);
                update.Parameters.AddWithValue("@policy", policy);
                update.Parameters.AddWithValue("@bucket", bucketHash);
                update.Parameters.AddWithValue("@start", windowStart);
                update.Parameters.AddWithValue("@seconds", windowSeconds);
                update.Parameters.AddWithValue("@count", requestCount);
                update.Parameters.AddWithValue("@now", normalizedNow);
                update.Parameters.AddWithValue("@expires", expires);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var insert = HostedSharedStateDatabase.Command(session, """
                    INSERT INTO dbo.hosted_shared_rate_limits
                        (scope_kind, scope_id, policy, bucket_hash, window_start,
                         window_seconds, request_count, rejected_count, updated_at, expires_at)
                    VALUES
                        (@kind, @scope, @policy, @bucket, @start,
                         @seconds, @count, 0, @now, @expires);
                    """);
                HostedIdempotencyStore.AddScope(insert, verifiedScope);
                insert.Parameters.AddWithValue("@policy", policy);
                insert.Parameters.AddWithValue("@bucket", bucketHash);
                insert.Parameters.AddWithValue("@start", windowStart);
                insert.Parameters.AddWithValue("@seconds", windowSeconds);
                insert.Parameters.AddWithValue("@count", requestCount);
                insert.Parameters.AddWithValue("@now", normalizedNow);
                insert.Parameters.AddWithValue("@expires", expires);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else if (requestCount < limit)
        {
            requestCount += 1;
            allowed = true;
            await using var update = HostedSharedStateDatabase.Command(session, """
                UPDATE dbo.hosted_shared_rate_limits
                SET request_count = @count,
                    updated_at = @now
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND policy = @policy
                  AND bucket_hash = @bucket;
                """);
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@policy", policy);
            update.Parameters.AddWithValue("@bucket", bucketHash);
            update.Parameters.AddWithValue("@count", requestCount);
            update.Parameters.AddWithValue("@now", normalizedNow);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            rejectedCount += 1;
            allowed = false;
            await using var update = HostedSharedStateDatabase.Command(session, """
                UPDATE dbo.hosted_shared_rate_limits
                SET rejected_count = @rejected,
                    updated_at = @now
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND policy = @policy
                  AND bucket_hash = @bucket;
                """);
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@policy", policy);
            update.Parameters.AddWithValue("@bucket", bucketHash);
            update.Parameters.AddWithValue("@rejected", rejectedCount);
            update.Parameters.AddWithValue("@now", normalizedNow);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        var retryAfter = allowed
            ? 0
            : Math.Max(1, (int)Math.Ceiling((windowEnd - normalizedNow).TotalSeconds));
        return new HostedRateLimitDecision(
            allowed,
            limit,
            Math.Max(0, limit - requestCount),
            retryAfter,
            rejectedCount,
            windowStart,
            windowEnd);
    }

    public async Task<int> CleanupExpiredAsync(
        HostedSharedScope scope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        int deleted;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_rate_limits
            WHERE scope_kind = @kind AND scope_id = @scope AND expires_at <= @now;
            """))
        {
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@now", now.ToUniversalTime());
            deleted = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }
}
