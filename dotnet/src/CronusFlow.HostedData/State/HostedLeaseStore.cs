using System.Text.RegularExpressions;
using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.State;

public sealed record HostedLeaseRecord(
    string ResourceType,
    string ResourceId,
    string OwnerId,
    DateTimeOffset AcquiredAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Shared leased records for scheduler locks and other single-owner claims.
/// A lease is free when absent or expired; two hosts cannot both acquire the
/// same resource, and an expired lease is recoverable after a crash.
/// </summary>
public sealed class HostedSharedLeaseStore
{
    public const string Table = "hosted_shared_leases";
    private static readonly Regex ResourceTypePattern = new(
        "^[a-z0-9][a-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly HostedSharedStateDatabase _database;

    public HostedSharedLeaseStore(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.SchedulerLock, environment);
        _database = new HostedSharedStateDatabase(options);
    }

    public async Task<HostedLeaseRecord?> TryAcquireAsync(
        HostedSharedScope scope,
        string? resourceType,
        string? resourceId,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = RequireResourceType(resourceType);
        var id = RequireSafeId(resourceId, "resource");
        var owner = RequireSafeId(ownerId, "owner");
        var duration = RequireDuration(leaseDuration);
        var normalizedNow = now.ToUniversalTime();
        var expiresAt = normalizedNow.Add(duration);

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                $"{type}|{id}",
                cancellationToken)
            .ConfigureAwait(false);

        var existing = await ReadAsync(session, verifiedScope, type, id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            await using var insert = HostedSharedStateDatabase.Command(session, """
                INSERT INTO dbo.hosted_shared_leases
                    (scope_kind, scope_id, resource_type, resource_id, owner_id,
                     acquired_at, expires_at, updated_at)
                VALUES
                    (@kind, @scope, @type, @id, @owner, @now, @expires, @now);
                """);
            HostedIdempotencyStore.AddScope(insert, verifiedScope);
            insert.Parameters.AddWithValue("@type", type);
            insert.Parameters.AddWithValue("@id", id);
            insert.Parameters.AddWithValue("@owner", owner);
            insert.Parameters.AddWithValue("@now", normalizedNow);
            insert.Parameters.AddWithValue("@expires", expiresAt);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            existing = new HostedLeaseRecord(type, id, owner, normalizedNow, expiresAt);
        }
        else if (existing.ExpiresAt <= normalizedNow
            || string.Equals(existing.OwnerId, owner, StringComparison.Ordinal))
        {
            var acquiredAt = existing.ExpiresAt <= normalizedNow ? normalizedNow : existing.AcquiredAt;
            await using var update = HostedSharedStateDatabase.Command(session, """
                UPDATE dbo.hosted_shared_leases
                SET owner_id = @owner,
                    acquired_at = @acquired,
                    expires_at = @expires,
                    updated_at = @now
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND resource_type = @type
                  AND resource_id = @id;
                """);
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@type", type);
            update.Parameters.AddWithValue("@id", id);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@acquired", acquiredAt);
            update.Parameters.AddWithValue("@expires", expiresAt);
            update.Parameters.AddWithValue("@now", normalizedNow);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            existing = new HostedLeaseRecord(type, id, owner, acquiredAt, expiresAt);
        }
        else
        {
            return null;
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return existing;
    }

    public async Task<bool> RenewAsync(
        HostedSharedScope scope,
        string? resourceType,
        string? resourceId,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = RequireResourceType(resourceType);
        var id = RequireSafeId(resourceId, "resource");
        var owner = RequireSafeId(ownerId, "owner");
        var duration = RequireDuration(leaseDuration);
        var normalizedNow = now.ToUniversalTime();
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                $"{type}|{id}",
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var update = HostedSharedStateDatabase.Command(session, """
            UPDATE dbo.hosted_shared_leases
            SET expires_at = @expires,
                updated_at = @now
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND resource_type = @type
              AND resource_id = @id
              AND owner_id = @owner
              AND expires_at > @now;
            """))
        {
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@type", type);
            update.Parameters.AddWithValue("@id", id);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@now", normalizedNow);
            update.Parameters.AddWithValue("@expires", normalizedNow.Add(duration));
            changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<bool> ReleaseAsync(
        HostedSharedScope scope,
        string? resourceType,
        string? resourceId,
        string? ownerId,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = RequireResourceType(resourceType);
        var id = RequireSafeId(resourceId, "resource");
        var owner = RequireSafeId(ownerId, "owner");
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                $"{type}|{id}",
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_leases
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND resource_type = @type
              AND resource_id = @id
              AND owner_id = @owner;
            """))
        {
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@type", type);
            delete.Parameters.AddWithValue("@id", id);
            delete.Parameters.AddWithValue("@owner", owner);
            changed = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<HostedLeaseRecord?> GetAsync(
        HostedSharedScope scope,
        string? resourceType,
        string? resourceId,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var type = RequireResourceType(resourceType);
        var id = RequireSafeId(resourceId, "resource");
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        return await ReadAsync(session, verifiedScope, type, id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> RecoverExpiredAsync(
        HostedSharedScope scope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        int deleted;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_leases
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

    internal static string RequireResourceType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !ResourceTypePattern.IsMatch(value.Trim().ToLowerInvariant()))
        {
            throw new HostedDataException(
                "The shared lease resource type must be a bounded lower-case identifier.",
                "lease_resource_type_invalid");
        }

        return value.Trim().ToLowerInvariant();
    }

    internal static string RequireSafeId(string? value, string name)
    {
        if (!HostedSharedScope.IsSafe(value))
        {
            throw new HostedDataException(
                $"A bounded shared-state {name} id is required.",
                "lease_resource_id_invalid");
        }

        return value!;
    }

    internal static TimeSpan RequireDuration(TimeSpan value)
    {
        if (value <= TimeSpan.Zero || value > TimeSpan.FromMinutes(30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                "Lease duration must be positive and at most 30 minutes.");
        }

        return value;
    }

    private static async Task<HostedLeaseRecord?> ReadAsync(
        CronusFlowSqlServerTenantSession session,
        HostedSharedScope scope,
        string resourceType,
        string resourceId,
        CancellationToken cancellationToken)
    {
        await using var select = HostedSharedStateDatabase.Command(session, """
            SELECT owner_id, acquired_at, expires_at
            FROM dbo.hosted_shared_leases
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND resource_type = @type
              AND resource_id = @id;
            """);
        HostedIdempotencyStore.AddScope(select, scope);
        select.Parameters.AddWithValue("@type", resourceType);
        select.Parameters.AddWithValue("@id", resourceId);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new HostedLeaseRecord(
            resourceType,
            resourceId,
            reader.GetString(0),
            reader.GetDateTimeOffset(1),
            reader.GetDateTimeOffset(2));
    }
}
