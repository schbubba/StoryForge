using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.Platform;

namespace CronusFlow.HostedData.Usage;

/// <summary>
/// Persists tenant usage and storage snapshots by explicit account and
/// organization. Writes are idempotent by tenant plus idempotency key and
/// contain only counts/cost fields. No prompts, secrets, raw provider content,
/// prices, charges or plan enforcement live here.
/// </summary>
public sealed class HostedUsageSnapshotService : IHostedUsageSnapshotService
{
    private const string Columns =
        "snapshot_id, account_id, organization_id, captured_at, seats, organizations, projects, "
        + "stored_objects, stored_bytes, jobs, runs, provider_input_tokens, provider_output_tokens, "
        + "provider_estimated_cost_usd, source_schema_version, idempotency_key";

    private static readonly Regex SafeId = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:@:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly Func<SqlConnection> _connectionFactory;
    private readonly IHostedObjectStorage? _objectStorage;
    private readonly IHostedUsageMetricsSource _metrics;
    private readonly TimeProvider _time;

    public HostedUsageSnapshotService(
        Func<SqlConnection> connectionFactory,
        IHostedUsageMetricsSource? metrics = null,
        IHostedObjectStorage? objectStorage = null,
        TimeProvider? time = null,
        Func<string, string?>? environment = null)
    {
        HostedDataPlaneFlags.EnsureEnabled(HostedDataPlaneFlags.UsageSnapshots, environment);
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _metrics = metrics ?? new EmptyHostedUsageMetricsSource();
        _objectStorage = objectStorage;
        _time = time ?? TimeProvider.System;
    }

    public TimeSpan Retention { get; init; } = HostedUsageSnapshotConstants.DefaultRetention;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteBatchAsync(
            connection,
            """
            IF OBJECT_ID(N'dbo.fn_cronusflow_hosted_usage_predicate', N'IF') IS NULL
            BEGIN
                EXEC(N'CREATE FUNCTION dbo.fn_cronusflow_hosted_usage_predicate
                    (@organization_id nvarchar(128))
                RETURNS TABLE
                WITH SCHEMABINDING
                AS
                RETURN (
                    SELECT 1 AS [allowed]
                    WHERE @organization_id IS NOT NULL
                      AND (@organization_id = CAST(SESSION_CONTEXT(N''organization_id'') AS nvarchar(128))
                           OR CAST(SESSION_CONTEXT(N''hosted_worker_trusted'') AS nvarchar(16)) = N''1'')
                );');
            END
            """,
            cancellationToken).ConfigureAwait(false);
        await ExecuteBatchAsync(
            connection,
            """
            IF OBJECT_ID(N'dbo.hosted_usage_snapshots', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.hosted_usage_snapshots (
                    snapshot_id nvarchar(128) NOT NULL,
                    account_id nvarchar(128) NOT NULL,
                    organization_id nvarchar(128) NOT NULL,
                    captured_at datetimeoffset(7) NOT NULL,
                    seats int NOT NULL,
                    organizations int NOT NULL,
                    projects int NOT NULL,
                    stored_objects int NOT NULL,
                    stored_bytes bigint NOT NULL,
                    jobs int NOT NULL,
                    runs int NOT NULL,
                    provider_input_tokens bigint NOT NULL,
                    provider_output_tokens bigint NOT NULL,
                    provider_estimated_cost_usd decimal(18,6) NOT NULL,
                    source_schema_version nvarchar(64) NOT NULL,
                    idempotency_key nvarchar(128) NOT NULL,
                    CONSTRAINT pk_hosted_usage_snapshots PRIMARY KEY (snapshot_id),
                    CONSTRAINT ck_hosted_usage_counts CHECK (
                        seats >= 0 AND organizations >= 0 AND projects >= 0
                        AND stored_objects >= 0 AND stored_bytes >= 0 AND jobs >= 0 AND runs >= 0
                        AND provider_input_tokens >= 0 AND provider_output_tokens >= 0
                        AND provider_estimated_cost_usd >= 0),
                    CONSTRAINT ck_hosted_usage_schema CHECK (source_schema_version = 'phase3-usage-v1')
                );
                CREATE UNIQUE INDEX ux_hosted_usage_idempotency
                    ON dbo.hosted_usage_snapshots (account_id, organization_id, idempotency_key);
                CREATE INDEX ix_hosted_usage_tenant_time
                    ON dbo.hosted_usage_snapshots (account_id, organization_id, captured_at DESC);
            END
            """,
            cancellationToken).ConfigureAwait(false);
        await ExecuteBatchAsync(
            connection,
            """
            IF OBJECT_ID(N'dbo.HostedUsageScopePolicy', N'SP') IS NULL
            BEGIN
                EXEC(N'CREATE SECURITY POLICY dbo.HostedUsageScopePolicy
                    ADD FILTER PREDICATE dbo.fn_cronusflow_hosted_usage_predicate([organization_id])
                        ON dbo.hosted_usage_snapshots,
                    ADD BLOCK PREDICATE dbo.fn_cronusflow_hosted_usage_predicate([organization_id])
                        ON dbo.hosted_usage_snapshots AFTER INSERT,
                    ADD BLOCK PREDICATE dbo.fn_cronusflow_hosted_usage_predicate([organization_id])
                        ON dbo.hosted_usage_snapshots AFTER UPDATE
                    WITH (STATE = ON);');
            END
            """,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteBatchAsync(
        SqlConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<HostedUsageSnapshot> CaptureAsync(
        string accountId,
        string organizationId,
        DateTimeOffset now,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var account = RequireId(accountId, nameof(accountId));
        var organization = RequireId(organizationId, nameof(organizationId));
        var key = RequireId(idempotencyKey, nameof(idempotencyKey));
        var capturedAt = now.ToUniversalTime();
        var counters = await _metrics.ReadAsync(account, organization, cancellationToken).ConfigureAwait(false);
        var storedObjects = 0;
        var storedBytes = 0L;
        if (_objectStorage is not null)
        {
            var usage = await _objectStorage
                .GetUsageAsync(new ObjectStorageScope(account, organization), cancellationToken)
                .ConfigureAwait(false);
            storedObjects = usage.ObjectCount;
            storedBytes = usage.TotalBytes;
        }

        if (counters.Seats < 0 || counters.Organizations < 0 || counters.Projects < 0
            || counters.Jobs < 0 || counters.Runs < 0
            || counters.ProviderInputTokens < 0 || counters.ProviderOutputTokens < 0
            || counters.ProviderEstimatedCostUsd < 0m
            || storedObjects < 0 || storedBytes < 0)
        {
            throw new HostedDataException("Usage counters must not be negative.", "usage_snapshot_invalid");
        }

        var snapshotId = $"usg_{Guid.NewGuid():N}";
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "organization_id", organization, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var existing = await FindByIdempotencyKeyAsync(connection, account, organization, key, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return existing;
            }

            await using var insert = connection.CreateCommand();
            insert.CommandText = $"""
                INSERT INTO dbo.hosted_usage_snapshots
                    ({Columns})
                VALUES
                    (@snapshot_id, @account_id, @organization_id, @captured_at, @seats,
                     @organizations, @projects, @stored_objects, @stored_bytes, @jobs, @runs,
                     @provider_input_tokens, @provider_output_tokens, @provider_estimated_cost_usd,
                     @source_schema_version, @idempotency_key);
                SELECT {Columns}
                FROM dbo.hosted_usage_snapshots
                WHERE snapshot_id = @snapshot_id;
                """;
            insert.Parameters.AddWithValue("@snapshot_id", snapshotId);
            insert.Parameters.AddWithValue("@account_id", account);
            insert.Parameters.AddWithValue("@organization_id", organization);
            insert.Parameters.AddWithValue("@captured_at", capturedAt);
            insert.Parameters.AddWithValue("@seats", counters.Seats);
            insert.Parameters.AddWithValue("@organizations", counters.Organizations);
            insert.Parameters.AddWithValue("@projects", counters.Projects);
            insert.Parameters.AddWithValue("@stored_objects", storedObjects);
            insert.Parameters.AddWithValue("@stored_bytes", storedBytes);
            insert.Parameters.AddWithValue("@jobs", counters.Jobs);
            insert.Parameters.AddWithValue("@runs", counters.Runs);
            insert.Parameters.AddWithValue("@provider_input_tokens", counters.ProviderInputTokens);
            insert.Parameters.AddWithValue("@provider_output_tokens", counters.ProviderOutputTokens);
            insert.Parameters.AddWithValue("@provider_estimated_cost_usd", counters.ProviderEstimatedCostUsd);
            insert.Parameters.AddWithValue("@source_schema_version", HostedUsageSnapshotConstants.SourceSchemaVersion);
            insert.Parameters.AddWithValue("@idempotency_key", key);
            try
            {
                await using var reader = await insert.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new HostedDataException("The usage snapshot was not stored.", "usage_snapshot_store_failed");
                }

                return ReadSnapshot(reader);
            }
            catch (SqlException exception) when (exception.Number is 2601 or 2627)
            {
                var raced = await FindByIdempotencyKeyAsync(connection, account, organization, key, cancellationToken)
                    .ConfigureAwait(false);
                return raced ?? throw new HostedDataException(
                    "The idempotent usage snapshot could not be read after a race.",
                    "usage_snapshot_store_failed");
            }
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<HostedUsageSnapshot?> GetLatestAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        var account = RequireId(accountId, nameof(accountId));
        var organization = RequireId(organizationId, nameof(organizationId));
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "organization_id", organization, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT TOP (1) {Columns}
                FROM dbo.hosted_usage_snapshots
                WHERE account_id = @account_id AND organization_id = @organization_id
                ORDER BY captured_at DESC, snapshot_id DESC;
                """;
            command.Parameters.AddWithValue("@account_id", account);
            command.Parameters.AddWithValue("@organization_id", organization);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? ReadSnapshot(reader)
                : null;
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<HostedUsageSnapshot>> ListAsync(
        string accountId,
        string organizationId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var account = RequireId(accountId, nameof(accountId));
        var organization = RequireId(organizationId, nameof(organizationId));
        if (limit is < 1 or > HostedUsageSnapshotConstants.MaxSnapshotsPerTenant)
        {
            throw new HostedDataException("The usage snapshot limit is not valid.", "usage_snapshot_invalid");
        }

        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "organization_id", organization, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT TOP (@limit) {Columns}
                FROM dbo.hosted_usage_snapshots
                WHERE account_id = @account_id AND organization_id = @organization_id
                ORDER BY captured_at DESC, snapshot_id DESC;
                """;
            command.Parameters.AddWithValue("@limit", limit);
            command.Parameters.AddWithValue("@account_id", account);
            command.Parameters.AddWithValue("@organization_id", organization);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var results = new List<HostedUsageSnapshot>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(ReadSnapshot(reader));
            }

            return results;
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Deletes snapshots older than the retention window.</summary>
    public async Task<int> PurgeExpiredAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (Retention <= TimeSpan.Zero || Retention > TimeSpan.FromDays(3660))
        {
            throw new HostedDataException("The usage snapshot retention window is not valid.", "usage_snapshot_invalid");
        }

        var cutoff = now.ToUniversalTime() - Retention;
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "hosted_worker_trusted", "1", cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM dbo.hosted_usage_snapshots WHERE captured_at < @cutoff;";
            command.Parameters.AddWithValue("@cutoff", cutoff);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private static async Task<HostedUsageSnapshot?> FindByIdempotencyKeyAsync(
        SqlConnection connection,
        string accountId,
        string organizationId,
        string key,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns}
            FROM dbo.hosted_usage_snapshots
            WHERE account_id = @account_id
              AND organization_id = @organization_id
              AND idempotency_key = @idempotency_key;
            """;
        command.Parameters.AddWithValue("@account_id", accountId);
        command.Parameters.AddWithValue("@organization_id", organizationId);
        command.Parameters.AddWithValue("@idempotency_key", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadSnapshot(reader)
            : null;
    }

    private static string RequireId(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeId.IsMatch(value))
        {
            throw new HostedDataException(
                $"{name} must be an explicit bounded tenant identifier.",
                "usage_snapshot_scope_invalid");
        }

        return value;
    }

    private static HostedUsageSnapshot ReadSnapshot(SqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetDateTimeOffset(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetInt64(8),
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt64(11),
            reader.GetInt64(12),
            reader.GetDecimal(13),
            reader.GetString(14),
            reader.GetString(15));
}
