using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.State;

public enum HostedMergeEventOutcome
{
    Claimed = 1,
    Duplicate = 2,
    InProgress = 3,
}

public sealed record HostedMergeEventClaim(
    HostedMergeEventOutcome Outcome,
    string EventType,
    string EventKey,
    string State,
    string? OwnerId,
    string? ResultCode,
    DateTimeOffset? CompletedAt);

/// <summary>
/// Shared merge/event claim and deduplication state. One host claims an event
/// key with a lease; duplicate deliveries see the completed result or an
/// in-progress claim instead of repeating side effects. Cross-tenant keys never
/// share a row.
/// </summary>
public sealed class HostedMergeEventStore
{
    public const string Table = "hosted_shared_merge_events";
    private readonly HostedSharedStateDatabase _database;

    public HostedMergeEventStore(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.MergeEvent, environment);
        _database = new HostedSharedStateDatabase(options);
    }

    public async Task<HostedMergeEventClaim> TryClaimAsync(
        HostedSharedScope scope,
        string? eventType,
        string? eventKey,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = HostedSharedLeaseStore.RequireResourceType(eventType);
        var key = HostedSharedLeaseStore.RequireSafeId(eventKey, "event");
        var owner = HostedSharedLeaseStore.RequireSafeId(ownerId, "owner");
        var duration = HostedSharedLeaseStore.RequireDuration(leaseDuration);
        var normalizedNow = now.ToUniversalTime();
        var leaseExpires = normalizedNow.Add(duration);

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                $"{type}|{key}",
                cancellationToken)
            .ConfigureAwait(false);
        var existing = await ReadAsync(session, verifiedScope, type, key, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            await using var insert = HostedSharedStateDatabase.Command(session, """
                INSERT INTO dbo.hosted_shared_merge_events
                    (scope_kind, scope_id, event_type, event_key, state, owner_id,
                     lease_expires_at, result_code, created_at, updated_at, completed_at)
                VALUES
                    (@kind, @scope, @type, @key, N'claimed', @owner,
                     @lease, NULL, @now, @now, NULL);
                """);
            HostedIdempotencyStore.AddScope(insert, verifiedScope);
            insert.Parameters.AddWithValue("@type", type);
            insert.Parameters.AddWithValue("@key", key);
            insert.Parameters.AddWithValue("@owner", owner);
            insert.Parameters.AddWithValue("@lease", leaseExpires);
            insert.Parameters.AddWithValue("@now", normalizedNow);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new HostedMergeEventClaim(
                HostedMergeEventOutcome.Claimed,
                type,
                key,
                "claimed",
                owner,
                null,
                null);
        }

        if (existing.State is "completed" or "failed")
        {
            return new HostedMergeEventClaim(
                HostedMergeEventOutcome.Duplicate,
                type,
                key,
                existing.State,
                existing.OwnerId,
                existing.ResultCode,
                existing.CompletedAt);
        }

        if (existing.LeaseExpiresAt is null || existing.LeaseExpiresAt <= normalizedNow)
        {
            await using var update = HostedSharedStateDatabase.Command(session, """
                UPDATE dbo.hosted_shared_merge_events
                SET state = N'claimed',
                    owner_id = @owner,
                    lease_expires_at = @lease,
                    updated_at = @now
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND event_type = @type
                  AND event_key = @key;
                """);
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@type", type);
            update.Parameters.AddWithValue("@key", key);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@lease", leaseExpires);
            update.Parameters.AddWithValue("@now", normalizedNow);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new HostedMergeEventClaim(
                HostedMergeEventOutcome.Claimed,
                type,
                key,
                "claimed",
                owner,
                null,
                null);
        }

        return new HostedMergeEventClaim(
            HostedMergeEventOutcome.InProgress,
            type,
            key,
            existing.State,
            existing.OwnerId,
            existing.ResultCode,
            existing.CompletedAt);
    }

    public async Task<bool> CompleteAsync(
        HostedSharedScope scope,
        string? eventType,
        string? eventKey,
        string? ownerId,
        DateTimeOffset now,
        string? resultCode,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = HostedSharedLeaseStore.RequireResourceType(eventType);
        var key = HostedSharedLeaseStore.RequireSafeId(eventKey, "event");
        var owner = HostedSharedLeaseStore.RequireSafeId(ownerId, "owner");
        var result = ValidateResultCode(resultCode);
        var normalizedNow = now.ToUniversalTime();
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                $"{type}|{key}",
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var update = HostedSharedStateDatabase.Command(session, """
            UPDATE dbo.hosted_shared_merge_events
            SET state = N'completed',
                result_code = @result,
                completed_at = @now,
                updated_at = @now,
                lease_expires_at = @now
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND event_type = @type
              AND event_key = @key
              AND state = N'claimed'
              AND owner_id = @owner;
            """))
        {
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@type", type);
            update.Parameters.AddWithValue("@key", key);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@result", (object?)result ?? DBNull.Value);
            update.Parameters.AddWithValue("@now", normalizedNow);
            changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<bool> FailAsync(
        HostedSharedScope scope,
        string? eventType,
        string? eventKey,
        string? ownerId,
        DateTimeOffset now,
        string? errorCode,
        bool retryable,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = HostedSharedLeaseStore.RequireResourceType(eventType);
        var key = HostedSharedLeaseStore.RequireSafeId(eventKey, "event");
        var owner = HostedSharedLeaseStore.RequireSafeId(ownerId, "owner");
        var code = ValidateResultCode(errorCode);
        var normalizedNow = now.ToUniversalTime();
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                $"{type}|{key}",
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        if (retryable)
        {
            await using var delete = HostedSharedStateDatabase.Command(session, """
                DELETE FROM dbo.hosted_shared_merge_events
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND event_type = @type
                  AND event_key = @key
                  AND state = N'claimed'
                  AND owner_id = @owner;
                """);
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@type", type);
            delete.Parameters.AddWithValue("@key", key);
            delete.Parameters.AddWithValue("@owner", owner);
            changed = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using var update = HostedSharedStateDatabase.Command(session, """
                UPDATE dbo.hosted_shared_merge_events
                SET state = N'failed',
                    result_code = @result,
                    completed_at = @now,
                    updated_at = @now,
                    lease_expires_at = @now
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND event_type = @type
                  AND event_key = @key
                  AND state = N'claimed'
                  AND owner_id = @owner;
                """);
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@type", type);
            update.Parameters.AddWithValue("@key", key);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@result", (object?)code ?? DBNull.Value);
            update.Parameters.AddWithValue("@now", normalizedNow);
            changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<HostedMergeEventClaim?> GetAsync(
        HostedSharedScope scope,
        string? eventType,
        string? eventKey,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = HostedSharedLeaseStore.RequireResourceType(eventType);
        var key = HostedSharedLeaseStore.RequireSafeId(eventKey, "event");
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        var stored = await ReadAsync(session, verifiedScope, type, key, cancellationToken)
            .ConfigureAwait(false);
        return stored is null
            ? null
            : new HostedMergeEventClaim(
                HostedMergeEventOutcome.Duplicate,
                type,
                key,
                stored.State,
                stored.OwnerId,
                stored.ResultCode,
                stored.CompletedAt);
    }

    public async Task<int> CleanupCompletedAsync(
        HostedSharedScope scope,
        DateTimeOffset completedBefore,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        int deleted;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_merge_events
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND state IN (N'completed', N'failed')
              AND completed_at <= @cutoff;
            """))
        {
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@cutoff", completedBefore.ToUniversalTime());
            deleted = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    private static async Task<StoredMergeRow?> ReadAsync(
        CronusFlowSqlServerTenantSession session,
        HostedSharedScope scope,
        string eventType,
        string eventKey,
        CancellationToken cancellationToken)
    {
        await using var select = HostedSharedStateDatabase.Command(session, """
            SELECT state, owner_id, lease_expires_at, result_code, completed_at
            FROM dbo.hosted_shared_merge_events
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND event_type = @type
              AND event_key = @key;
            """);
        HostedIdempotencyStore.AddScope(select, scope);
        select.Parameters.AddWithValue("@type", eventType);
        select.Parameters.AddWithValue("@key", eventKey);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new StoredMergeRow(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetDateTimeOffset(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetDateTimeOffset(4));
    }

    private static string? ValidateResultCode(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > 64 || value.Any(char.IsControl))
        {
            throw new HostedDataException("The merge/event result code is not valid.", "merge_event_result_invalid");
        }

        return value;
    }

    private sealed record StoredMergeRow(
        string State,
        string? OwnerId,
        DateTimeOffset? LeaseExpiresAt,
        string? ResultCode,
        DateTimeOffset? CompletedAt);
}
