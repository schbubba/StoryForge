using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.State;

public sealed record HostedAdmissionLease(
    string AdmissionId,
    string Pool,
    int SlotIndex,
    string OwnerId,
    DateTimeOffset AcquiredAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Shared runtime admission and per-tenant concurrency cap. Slots are leased
/// rows keyed by tenant/trusted scope and pool, so the cap holds across hosts
/// and expired slots recover after a crash. A missing or wrong tenant scope
/// fails closed.
/// </summary>
public sealed class HostedRuntimeAdmissionService
{
    public const string Table = "hosted_shared_admission_slots";
    private readonly HostedSharedStateDatabase _database;

    public HostedRuntimeAdmissionService(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.RuntimeAdmission, environment);
        _database = new HostedSharedStateDatabase(options);
    }

    public async Task<HostedAdmissionLease?> TryAdmitAsync(
        HostedSharedScope scope,
        string? pool,
        int maxConcurrent,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var normalizedPool = HostedSharedLeaseStore.RequireResourceType(pool);
        if (maxConcurrent is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrent));
        }

        var owner = HostedSharedLeaseStore.RequireSafeId(ownerId, "owner");
        var duration = HostedSharedLeaseStore.RequireDuration(leaseDuration);
        var normalizedNow = now.ToUniversalTime();
        var expiresAt = normalizedNow.Add(duration);
        var admissionId = "adm_" + Guid.NewGuid().ToString("N");

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                normalizedPool,
                cancellationToken)
            .ConfigureAwait(false);

        var slots = new Dictionary<int, DateTimeOffset>();
        await using (var select = HostedSharedStateDatabase.Command(session, """
            SELECT slot_index, expires_at
            FROM dbo.hosted_shared_admission_slots
            WHERE scope_kind = @kind AND scope_id = @scope AND pool = @pool;
            """))
        {
            HostedIdempotencyStore.AddScope(select, verifiedScope);
            select.Parameters.AddWithValue("@pool", normalizedPool);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                slots[reader.GetInt32(0)] = reader.GetDateTimeOffset(1);
            }
        }

        var chosen = 0;
        for (var slot = 1; slot <= maxConcurrent; slot++)
        {
            if (!slots.TryGetValue(slot, out var existingExpiry) || existingExpiry <= normalizedNow)
            {
                chosen = slot;
                break;
            }
        }

        if (chosen == 0)
        {
            return null;
        }

        if (slots.ContainsKey(chosen))
        {
            await using var update = HostedSharedStateDatabase.Command(session, """
                UPDATE dbo.hosted_shared_admission_slots
                SET owner_id = @owner,
                    admission_id = @admission,
                    acquired_at = @now,
                    expires_at = @expires,
                    updated_at = @now
                WHERE scope_kind = @kind
                  AND scope_id = @scope
                  AND pool = @pool
                  AND slot_index = @slot;
                """);
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@pool", normalizedPool);
            update.Parameters.AddWithValue("@slot", chosen);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@admission", admissionId);
            update.Parameters.AddWithValue("@now", normalizedNow);
            update.Parameters.AddWithValue("@expires", expiresAt);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using var insert = HostedSharedStateDatabase.Command(session, """
                INSERT INTO dbo.hosted_shared_admission_slots
                    (scope_kind, scope_id, pool, slot_index, owner_id, admission_id,
                     acquired_at, expires_at, updated_at)
                VALUES
                    (@kind, @scope, @pool, @slot, @owner, @admission,
                     @now, @expires, @now);
                """);
            HostedIdempotencyStore.AddScope(insert, verifiedScope);
            insert.Parameters.AddWithValue("@pool", normalizedPool);
            insert.Parameters.AddWithValue("@slot", chosen);
            insert.Parameters.AddWithValue("@owner", owner);
            insert.Parameters.AddWithValue("@admission", admissionId);
            insert.Parameters.AddWithValue("@now", normalizedNow);
            insert.Parameters.AddWithValue("@expires", expiresAt);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new HostedAdmissionLease(admissionId, normalizedPool, chosen, owner, normalizedNow, expiresAt);
    }

    public async Task<HostedAdmissionLease> AdmitAsync(
        HostedSharedScope scope,
        string? pool,
        int maxConcurrent,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var lease = await TryAdmitAsync(
                scope,
                pool,
                maxConcurrent,
                ownerId,
                now,
                leaseDuration,
                cancellationToken)
            .ConfigureAwait(false);
        return lease ?? throw new HostedDataException(
            "The runtime admission cap is reached for this tenant and pool.",
            "runtime_admission_cap_reached");
    }

    public async Task<bool> RenewAsync(
        HostedSharedScope scope,
        HostedAdmissionLease lease,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var duration = HostedSharedLeaseStore.RequireDuration(leaseDuration);
        var normalizedNow = now.ToUniversalTime();
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                lease.Pool,
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var update = HostedSharedStateDatabase.Command(session, """
            UPDATE dbo.hosted_shared_admission_slots
            SET expires_at = @expires,
                updated_at = @now
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND pool = @pool
              AND slot_index = @slot
              AND owner_id = @owner
              AND admission_id = @admission
              AND expires_at > @now;
            """))
        {
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@pool", lease.Pool);
            update.Parameters.AddWithValue("@slot", lease.SlotIndex);
            update.Parameters.AddWithValue("@owner", lease.OwnerId);
            update.Parameters.AddWithValue("@admission", lease.AdmissionId);
            update.Parameters.AddWithValue("@now", normalizedNow);
            update.Parameters.AddWithValue("@expires", normalizedNow.Add(duration));
            changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<bool> ReleaseAsync(
        HostedSharedScope scope,
        HostedAdmissionLease lease,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                lease.Pool,
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_admission_slots
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND pool = @pool
              AND slot_index = @slot
              AND owner_id = @owner
              AND admission_id = @admission;
            """))
        {
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@pool", lease.Pool);
            delete.Parameters.AddWithValue("@slot", lease.SlotIndex);
            delete.Parameters.AddWithValue("@owner", lease.OwnerId);
            delete.Parameters.AddWithValue("@admission", lease.AdmissionId);
            changed = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<int> GetActiveCountAsync(
        HostedSharedScope scope,
        string? pool,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var normalizedPool = HostedSharedLeaseStore.RequireResourceType(pool);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await using var select = HostedSharedStateDatabase.Command(session, """
            SELECT COUNT(*)
            FROM dbo.hosted_shared_admission_slots
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND pool = @pool
              AND expires_at > @now;
            """);
        HostedIdempotencyStore.AddScope(select, verifiedScope);
        select.Parameters.AddWithValue("@pool", normalizedPool);
        select.Parameters.AddWithValue("@now", now.ToUniversalTime());
        var result = await select.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<int> RecoverExpiredAsync(
        HostedSharedScope scope,
        string? pool,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var normalizedPool = HostedSharedLeaseStore.RequireResourceType(pool);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                normalizedPool,
                cancellationToken)
            .ConfigureAwait(false);
        int deleted;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_admission_slots
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND pool = @pool
              AND expires_at <= @now;
            """))
        {
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@pool", normalizedPool);
            delete.Parameters.AddWithValue("@now", now.ToUniversalTime());
            deleted = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }
}
