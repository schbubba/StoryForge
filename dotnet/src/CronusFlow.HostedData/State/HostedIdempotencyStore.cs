using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData;
using CronusFlow.Platform;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.State;

public sealed record HostedIdempotentResponse(
    int StatusCode,
    string? ContentType,
    string? Location,
    byte[]? Body,
    string? ETag = null);

public enum HostedIdempotencyBeginOutcome
{
    Claimed = 1,
    Replayed = 2,
    InProgress = 3,
}

public sealed record HostedIdempotencyBegin(
    HostedIdempotencyBeginOutcome Outcome,
    string ClaimOwner,
    HostedIdempotentResponse? Response,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Shared SQL Server idempotency store. Claims are atomic across processes;
/// a repeated key with the same fingerprint replays the first result, and a
/// fingerprint mismatch fails closed. In-flight claims expire so a crashed
/// host cannot hold a key forever.
/// </summary>
public sealed class HostedIdempotencyStore
{
    public const string Table = "hosted_shared_idempotency_keys";
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan DefaultClaimLease = TimeSpan.FromSeconds(30);

    private readonly HostedSharedStateDatabase _database;
    private readonly Func<DateTimeOffset> _clock;

    public HostedIdempotencyStore(
        CronusFlowSqlServerOptions options,
        Func<DateTimeOffset>? clock = null,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.Idempotency, environment);
        _database = new HostedSharedStateDatabase(options);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<HostedIdempotencyBegin> BeginAsync(
        HostedSharedScope scope,
        string? idempotencyKey,
        string? requestFingerprint,
        DateTimeOffset now,
        TimeSpan? lifetime = null,
        TimeSpan? claimLease = null,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var key = PlatformRules.RequireIdempotencyKey(idempotencyKey);
        var fingerprint = RequireFingerprint(requestFingerprint);
        var retention = ValidateLifetime(lifetime ?? DefaultLifetime, nameof(lifetime));
        var lease = ValidateLifetime(claimLease ?? DefaultClaimLease, nameof(claimLease));
        var normalizedNow = now.ToUniversalTime();
        var newExpiry = normalizedNow.Add(retention);
        var newLeaseExpiry = normalizedNow.Add(lease);

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                key,
                cancellationToken)
            .ConfigureAwait(false);

        var existing = await ReadAsync(session, verifiedScope, key, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new HostedDataException(
                    "The idempotency key was used with a different request fingerprint.",
                    "idempotency_fingerprint_mismatch");
            }

            if (existing.ExpiresAt <= normalizedNow)
            {
                await DeleteAsync(session, verifiedScope, key, cancellationToken).ConfigureAwait(false);
                existing = null;
            }
            else if (existing.State == "completed")
            {
                return new HostedIdempotencyBegin(
                    HostedIdempotencyBeginOutcome.Replayed,
                    string.Empty,
                    existing.Response,
                    existing.ExpiresAt);
            }
            else if (existing.LeaseExpiresAt > normalizedNow)
            {
                return new HostedIdempotencyBegin(
                    HostedIdempotencyBeginOutcome.InProgress,
                    string.Empty,
                    null,
                    existing.LeaseExpiresAt);
            }
            else
            {
                var newOwner = NewClaimOwner();
                await using var update = HostedSharedStateDatabase.Command(session, """
                    UPDATE dbo.hosted_shared_idempotency_keys
                    SET claim_owner = @owner,
                        lease_expires_at = @lease,
                        expires_at = @expires,
                        updated_at = @now
                    WHERE scope_kind = @kind
                      AND scope_id = @scope
                      AND idempotency_key = @key
                      AND state = N'in_progress';
                    """);
                update.Parameters.AddWithValue("@owner", newOwner);
                update.Parameters.AddWithValue("@lease", newLeaseExpiry);
                update.Parameters.AddWithValue("@expires", newExpiry);
                update.Parameters.AddWithValue("@now", normalizedNow);
                AddScope(update, verifiedScope);
                update.Parameters.AddWithValue("@key", key);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await session.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new HostedIdempotencyBegin(
                    HostedIdempotencyBeginOutcome.Claimed,
                    newOwner,
                    null,
                    newExpiry);
            }
        }

        var claimOwner = NewClaimOwner();
        await using (var insert = HostedSharedStateDatabase.Command(session, """
            INSERT INTO dbo.hosted_shared_idempotency_keys
                (scope_kind, scope_id, idempotency_key, request_fingerprint, state,
                 claim_owner, response_status, response_content_type, response_location,
                 response_body, response_etag, created_at, updated_at, expires_at, lease_expires_at)
            VALUES
                (@kind, @scope, @key, @fingerprint, N'in_progress',
                 @owner, NULL, NULL, NULL, NULL, NULL, @now, @now, @expires, @lease);
            """))
        {
            AddScope(insert, verifiedScope);
            insert.Parameters.AddWithValue("@key", key);
            insert.Parameters.AddWithValue("@fingerprint", fingerprint);
            insert.Parameters.AddWithValue("@owner", claimOwner);
            insert.Parameters.AddWithValue("@now", normalizedNow);
            insert.Parameters.AddWithValue("@expires", newExpiry);
            insert.Parameters.AddWithValue("@lease", newLeaseExpiry);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new HostedIdempotencyBegin(
            HostedIdempotencyBeginOutcome.Claimed,
            claimOwner,
            null,
            newExpiry);
    }

    public async Task CompleteAsync(
        HostedSharedScope scope,
        string? idempotencyKey,
        string? claimOwner,
        HostedIdempotentResponse response,
        DateTimeOffset now,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var key = PlatformRules.RequireIdempotencyKey(idempotencyKey);
        var owner = RequireOwner(claimOwner);
        ValidateResponse(response);
        var retention = ValidateLifetime(lifetime ?? DefaultLifetime, nameof(lifetime));
        var normalizedNow = now.ToUniversalTime();

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                key,
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var update = HostedSharedStateDatabase.Command(session, """
            UPDATE dbo.hosted_shared_idempotency_keys
            SET state = N'completed',
                response_status = @status,
                response_content_type = @contentType,
                response_location = @location,
                response_body = @body,
                response_etag = @etag,
                updated_at = @now,
                expires_at = @expires,
                lease_expires_at = @now
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND idempotency_key = @key
              AND state = N'in_progress'
              AND claim_owner = @owner;
            """))
        {
            AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@key", key);
            update.Parameters.AddWithValue("@owner", owner);
            update.Parameters.AddWithValue("@status", response.StatusCode);
            update.Parameters.AddWithValue("@contentType", (object?)response.ContentType ?? DBNull.Value);
            update.Parameters.AddWithValue("@location", (object?)response.Location ?? DBNull.Value);
            update.Parameters.AddWithValue("@body", (object?)response.Body ?? DBNull.Value);
            update.Parameters.AddWithValue("@etag", (object?)response.ETag ?? DBNull.Value);
            update.Parameters.AddWithValue("@now", normalizedNow);
            update.Parameters.AddWithValue("@expires", normalizedNow.Add(retention));
            changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (changed != 1)
        {
            throw new HostedDataException(
                "The idempotency claim is no longer owned by this caller.",
                "idempotency_claim_lost");
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> AbortAsync(
        HostedSharedScope scope,
        string? idempotencyKey,
        string? claimOwner,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var key = PlatformRules.RequireIdempotencyKey(idempotencyKey);
        var owner = RequireOwner(claimOwner);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                key,
                cancellationToken)
            .ConfigureAwait(false);
        int changed;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_idempotency_keys
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND idempotency_key = @key
              AND state = N'in_progress'
              AND claim_owner = @owner;
            """))
        {
            AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@key", key);
            delete.Parameters.AddWithValue("@owner", owner);
            changed = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed == 1;
    }

    public async Task<HostedIdempotentResponse> ExecuteAsync(
        HostedSharedScope scope,
        string? idempotencyKey,
        string? requestFingerprint,
        Func<CancellationToken, Task<HostedIdempotentResponse>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var key = PlatformRules.RequireIdempotencyKey(idempotencyKey);
        var fingerprint = RequireFingerprint(requestFingerprint);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock();
            var begin = await BeginAsync(
                    verifiedScope,
                    key,
                    fingerprint,
                    now,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            switch (begin.Outcome)
            {
                case HostedIdempotencyBeginOutcome.Replayed:
                    return begin.Response!;
                case HostedIdempotencyBeginOutcome.Claimed:
                    try
                    {
                        var response = await action(cancellationToken).ConfigureAwait(false);
                        await CompleteAsync(
                                verifiedScope,
                                key,
                                begin.ClaimOwner,
                                response,
                                _clock(),
                                cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                        return response;
                    }
                    catch
                    {
                        try
                        {
                            await AbortAsync(verifiedScope, key, begin.ClaimOwner, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                            // The lease expiry releases the claim after a crash.
                        }

                        throw;
                    }
                default:
                    if (DateTimeOffset.UtcNow >= deadline)
                    {
                        throw new HostedDataException(
                            "The concurrent idempotent request did not finish in time.",
                            "idempotency_in_progress_timeout");
                    }

                    await Task.Delay(25, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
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
            DELETE FROM dbo.hosted_shared_idempotency_keys
            WHERE scope_kind = @kind AND scope_id = @scope AND expires_at <= @now;
            """))
        {
            AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@now", now.ToUniversalTime());
            deleted = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    internal static void AddScope(SqlCommand command, HostedSharedScope scope)
    {
        command.Parameters.AddWithValue("@kind", scope.Kind);
        command.Parameters.AddWithValue("@scope", scope.Id);
    }

    private static async Task<StoredRow?> ReadAsync(
        CronusFlowSqlServerTenantSession session,
        HostedSharedScope scope,
        string key,
        CancellationToken cancellationToken)
    {
        await using var select = HostedSharedStateDatabase.Command(session, """
            SELECT request_fingerprint, state, claim_owner, response_status,
                   response_content_type, response_location, response_body,
                   response_etag, expires_at, lease_expires_at
            FROM dbo.hosted_shared_idempotency_keys
            WHERE scope_kind = @kind AND scope_id = @scope AND idempotency_key = @key;
            """);
        AddScope(select, scope);
        select.Parameters.AddWithValue("@key", key);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var state = reader.GetString(1);
        HostedIdempotentResponse? response = null;
        if (state == "completed")
        {
            response = new HostedIdempotentResponse(
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : (byte[])reader[6],
                reader.IsDBNull(7) ? null : reader.GetString(7));
        }

        return new StoredRow(
            reader.GetString(0),
            state,
            reader.GetString(2),
            response,
            reader.GetDateTimeOffset(8),
            reader.GetDateTimeOffset(9));
    }

    private static async Task DeleteAsync(
        CronusFlowSqlServerTenantSession session,
        HostedSharedScope scope,
        string key,
        CancellationToken cancellationToken)
    {
        await using var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_idempotency_keys
            WHERE scope_kind = @kind AND scope_id = @scope AND idempotency_key = @key;
            """);
        AddScope(delete, scope);
        delete.Parameters.AddWithValue("@key", key);
        await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string RequireFingerprint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(char.IsControl))
        {
            throw new HostedDataException(
                "A bounded request fingerprint is required.",
                "idempotency_fingerprint_invalid");
        }

        return value;
    }

    private static string RequireOwner(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl))
        {
            throw new HostedDataException("A bounded claim owner is required.", "idempotency_claim_invalid");
        }

        return value;
    }

    private static TimeSpan ValidateLifetime(TimeSpan value, string name)
    {
        if (value <= TimeSpan.Zero || value > TimeSpan.FromDays(30))
        {
            throw new ArgumentOutOfRangeException(name, "Lifetime must be positive and at most 30 days.");
        }

        return value;
    }

    private static void ValidateResponse(HostedIdempotentResponse response)
    {
        if (response.StatusCode is < 100 or > 599)
        {
            throw new HostedDataException("The stored response status is not valid.", "idempotency_response_invalid");
        }

        if (response.ContentType is { Length: > 256 }
            || response.Location is { Length: > 512 }
            || response.ETag is { Length: > 128 }
            || response.Body is { Length: > 1_048_576 })
        {
            throw new HostedDataException("The stored response exceeds bounded limits.", "idempotency_response_invalid");
        }
    }

    private static string NewClaimOwner() => "claim_" + Guid.NewGuid().ToString("N");

    private sealed record StoredRow(
        string Fingerprint,
        string State,
        string ClaimOwner,
        HostedIdempotentResponse? Response,
        DateTimeOffset ExpiresAt,
        DateTimeOffset LeaseExpiresAt);
}
