using System.Data;
using System.Globalization;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.State;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.Queue;

/// <summary>
/// Shared SQL Server-backed job/outbox queue with explicit tenant or trusted
/// tags, atomic leases, heartbeats, retries, dead-letter handling and lease
/// recovery. Hosted worker loops are default-off and separate from self-hosted
/// single-process behavior.
/// </summary>
public sealed class HostedJobQueue : IHostedJobQueue
{
    private const string JobColumns =
        "job_id, organization_id, trusted, queue, job_type, payload_json, state, attempts, "
        + "max_attempts, lease_owner, lease_expires_at, next_attempt_at, error_code, "
        + "created_at, updated_at, completed_at";

    private readonly Func<SqlConnection> _connectionFactory;
    private readonly TimeProvider _time;

    public HostedJobQueue(
        Func<SqlConnection> connectionFactory,
        TimeProvider? time = null,
        Func<string, string?>? environment = null)
    {
        HostedDataPlaneFlags.EnsureEnabled(HostedDataPlaneFlags.JobQueue, environment);
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _time = time ?? TimeProvider.System;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteBatchAsync(
            connection,
            """
            IF OBJECT_ID(N'dbo.fn_cronusflow_hosted_job_predicate', N'IF') IS NULL
            BEGIN
                EXEC(N'CREATE FUNCTION dbo.fn_cronusflow_hosted_job_predicate
                    (@organization_id nvarchar(128), @trusted bit)
                RETURNS TABLE
                WITH SCHEMABINDING
                AS
                RETURN (
                    SELECT 1 AS [allowed]
                    WHERE CAST(SESSION_CONTEXT(N''hosted_worker_trusted'') AS nvarchar(16)) = N''1''
                       OR (@trusted = 0
                           AND @organization_id IS NOT NULL
                           AND @organization_id = CAST(SESSION_CONTEXT(N''organization_id'') AS nvarchar(128)))
                );');
            END
            """,
            cancellationToken).ConfigureAwait(false);
        await ExecuteBatchAsync(
            connection,
            """
            IF OBJECT_ID(N'dbo.hosted_jobs', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.hosted_jobs (
                    job_id nvarchar(128) NOT NULL,
                    organization_id nvarchar(128) NULL,
                    trusted bit NOT NULL CONSTRAINT df_hosted_jobs_trusted DEFAULT (0),
                    queue nvarchar(64) NOT NULL,
                    job_type nvarchar(128) NOT NULL,
                    payload_json nvarchar(max) NOT NULL,
                    idempotency_key nvarchar(128) NULL,
                    state nvarchar(16) NOT NULL,
                    attempts int NOT NULL CONSTRAINT df_hosted_jobs_attempts DEFAULT (0),
                    max_attempts int NOT NULL CONSTRAINT df_hosted_jobs_max_attempts DEFAULT (3),
                    lease_owner nvarchar(128) NULL,
                    lease_expires_at datetimeoffset(7) NULL,
                    next_attempt_at datetimeoffset(7) NULL,
                    error_code nvarchar(64) NULL,
                    created_at datetimeoffset(7) NOT NULL,
                    updated_at datetimeoffset(7) NOT NULL,
                    completed_at datetimeoffset(7) NULL,
                    CONSTRAINT pk_hosted_jobs PRIMARY KEY (job_id),
                    CONSTRAINT ck_hosted_jobs_scope CHECK (
                        (trusted = 1 AND organization_id IS NULL)
                        OR (trusted = 0 AND organization_id IS NOT NULL AND LEN(organization_id) > 0)),
                    CONSTRAINT ck_hosted_jobs_state CHECK (
                        state IN ('queued','leased','retrying','completed','failed','dead_letter','cancelled')),
                    CONSTRAINT ck_hosted_jobs_attempts CHECK (attempts >= 0),
                    CONSTRAINT ck_hosted_jobs_max_attempts CHECK (max_attempts BETWEEN 1 AND 20),
                    CONSTRAINT ck_hosted_jobs_lease CHECK (
                        (state = 'leased' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL)
                        OR (state <> 'leased' AND lease_owner IS NULL AND lease_expires_at IS NULL)),
                    CONSTRAINT ck_hosted_jobs_payload CHECK (LEN(payload_json) > 0 AND LEN(payload_json) <= 1048576)
                );
                CREATE INDEX ix_hosted_jobs_claim
                    ON dbo.hosted_jobs (queue, state, next_attempt_at, created_at, job_id);
                CREATE INDEX ix_hosted_jobs_lease
                    ON dbo.hosted_jobs (queue, lease_expires_at);
                CREATE UNIQUE INDEX ux_hosted_jobs_idempotency
                    ON dbo.hosted_jobs (queue, organization_id, idempotency_key)
                    WHERE idempotency_key IS NOT NULL;
            END
            """,
            cancellationToken).ConfigureAwait(false);
        await ExecuteBatchAsync(
            connection,
            """
            IF OBJECT_ID(N'dbo.HostedJobScopePolicy', N'SP') IS NULL
            BEGIN
                EXEC(N'CREATE SECURITY POLICY dbo.HostedJobScopePolicy
                    ADD FILTER PREDICATE dbo.fn_cronusflow_hosted_job_predicate([organization_id], [trusted]) ON dbo.hosted_jobs,
                    ADD BLOCK PREDICATE dbo.fn_cronusflow_hosted_job_predicate([organization_id], [trusted]) ON dbo.hosted_jobs AFTER INSERT,
                    ADD BLOCK PREDICATE dbo.fn_cronusflow_hosted_job_predicate([organization_id], [trusted]) ON dbo.hosted_jobs AFTER UPDATE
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

    public async Task<HostedJobRecord> EnqueueAsync(
        HostedEnqueueJobRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (organizationId, trusted) = HostedJobQueueValidation.ValidateScope(
            request.OrganizationId,
            request.Trusted);
        var queue = HostedJobQueueValidation.RequireName(request.Queue, nameof(request.Queue));
        var jobType = HostedJobQueueValidation.RequireName(request.JobType, nameof(request.JobType), 128);
        if (string.IsNullOrWhiteSpace(request.PayloadJson)
            || request.PayloadJson.Length > HostedJobQueueValidation.MaxPayloadLength
            || request.PayloadJson.Contains('\0'))
        {
            throw new HostedDataException(
                "The job payload JSON is missing or too large.",
                "job_validation_failed");
        }

        if (request.MaxAttempts is < 1 or > 20)
        {
            throw new HostedDataException(
                "Job max attempts must be between 1 and 20.",
                "job_validation_failed");
        }

        var idempotencyKey = HostedJobQueueValidation.OptionalText(
            request.IdempotencyKey,
            nameof(request.IdempotencyKey),
            128);
        var jobId = request.JobId is null
            ? $"job_{Guid.NewGuid():N}"
            : HostedJobQueueValidation.RequireId(request.JobId, nameof(request.JobId));
        var now = _time.GetUtcNow();
        var nextAttemptAt = request.NextAttemptAt?.ToUniversalTime();
        var initialState = HostedJobStates.Queued;

        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await SetScopeContextAsync(connection, organizationId, trusted, cancellationToken).ConfigureAwait(false);
        try
        {
            if (idempotencyKey is not null)
            {
                var existing = await FindByIdempotencyKeyAsync(
                        connection,
                        queue,
                        organizationId,
                        idempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (existing is not null)
                {
                    return existing;
                }
            }

            await using var insert = connection.CreateCommand();
            insert.CommandText = $"""
                INSERT INTO dbo.hosted_jobs
                    (job_id, organization_id, trusted, queue, job_type, payload_json, idempotency_key,
                     state, attempts, max_attempts, lease_owner, lease_expires_at, next_attempt_at,
                     error_code, created_at, updated_at, completed_at)
                VALUES
                    (@job_id, @organization_id, @trusted, @queue, @job_type, @payload_json, @idempotency_key,
                     @state, 0, @max_attempts, NULL, NULL, @next_attempt_at,
                     NULL, @now, @now, NULL);
                SELECT {JobColumns} FROM dbo.hosted_jobs WHERE job_id = @job_id;
                """;
            insert.Parameters.AddWithValue("@job_id", jobId);
            insert.Parameters.AddWithValue("@organization_id", (object?)organizationId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@trusted", trusted);
            insert.Parameters.AddWithValue("@queue", queue);
            insert.Parameters.AddWithValue("@job_type", jobType);
            insert.Parameters.AddWithValue("@payload_json", request.PayloadJson);
            insert.Parameters.AddWithValue("@idempotency_key", (object?)idempotencyKey ?? DBNull.Value);
            insert.Parameters.AddWithValue("@state", initialState);
            insert.Parameters.AddWithValue("@max_attempts", request.MaxAttempts);
            insert.Parameters.AddWithValue("@next_attempt_at", (object?)nextAttemptAt ?? DBNull.Value);
            insert.Parameters.AddWithValue("@now", now);

            try
            {
                await using var reader = await insert.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new HostedDataException("The job was not stored.", "job_store_failed");
                }

                return ReadJob(reader);
            }
            catch (SqlException exception) when (
                exception.Number is 2601 or 2627 && idempotencyKey is not null)
            {
                var existing = await FindByIdempotencyKeyAsync(
                        connection,
                        queue,
                        organizationId,
                        idempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false);
                return existing ?? throw new HostedDataException(
                    "The idempotent job could not be read after a race.",
                    "job_store_failed");
            }
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<HostedJobRecord?> ClaimNextAsync(
        string queue,
        string workerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var queueName = HostedJobQueueValidation.RequireName(queue, nameof(queue));
        var worker = HostedJobQueueValidation.RequireId(workerId, nameof(workerId));
        if (leaseDuration <= TimeSpan.Zero || leaseDuration > TimeSpan.FromHours(24))
        {
            throw new HostedDataException(
                "Lease duration must be greater than zero and at most 24 hours.",
                "job_validation_failed");
        }

        var leaseExpiresAt = now.Add(leaseDuration);
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "hosted_worker_trusted", "1", cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var transaction = (SqlTransaction)await connection
                .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                .ConfigureAwait(false);
            try
            {
                await using var claim = connection.CreateCommand();
                claim.Transaction = transaction;
                claim.CommandText = $"""
                    WITH candidate AS (
                        SELECT TOP (1) job_id
                        FROM dbo.hosted_jobs WITH (UPDLOCK, READPAST, ROWLOCK)
                        WHERE queue = @queue
                          AND attempts < max_attempts
                          AND (
                              (state IN ('queued','retrying')
                               AND (next_attempt_at IS NULL OR next_attempt_at <= @now))
                              OR (state = 'leased' AND lease_expires_at <= @now)
                          )
                        ORDER BY created_at, job_id
                    )
                    UPDATE dbo.hosted_jobs
                    SET state = 'leased',
                        lease_owner = @worker_id,
                        lease_expires_at = @lease_expires_at,
                        attempts = attempts + 1,
                        next_attempt_at = NULL,
                        error_code = NULL,
                        updated_at = @now
                    OUTPUT inserted.{JobColumns.Replace(", ", ", inserted.")}
                    FROM dbo.hosted_jobs
                    INNER JOIN candidate ON candidate.job_id = dbo.hosted_jobs.job_id;
                    """;
                claim.Parameters.AddWithValue("@queue", queueName);
                claim.Parameters.AddWithValue("@now", now);
                claim.Parameters.AddWithValue("@worker_id", worker);
                claim.Parameters.AddWithValue("@lease_expires_at", leaseExpiresAt);
                await using var reader = await claim.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                HostedJobRecord? record = null;
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    record = ReadJob(reader);
                }

                await reader.DisposeAsync().ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return record;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<bool> HeartbeatAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        DateTimeOffset leaseExpiresAt,
        CancellationToken cancellationToken = default)
    {
        var id = HostedJobQueueValidation.RequireId(jobId, nameof(jobId));
        var worker = HostedJobQueueValidation.RequireId(workerId, nameof(workerId));
        if (leaseExpiresAt <= now)
        {
            throw new HostedDataException("The heartbeat lease must expire in the future.", "job_validation_failed");
        }

        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "hosted_worker_trusted", "1", cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE dbo.hosted_jobs
                SET lease_expires_at = @lease_expires_at,
                    updated_at = @now
                WHERE job_id = @job_id
                  AND state = 'leased'
                  AND lease_owner = @worker_id;
                """;
            command.Parameters.AddWithValue("@job_id", id);
            command.Parameters.AddWithValue("@worker_id", worker);
            command.Parameters.AddWithValue("@now", now);
            command.Parameters.AddWithValue("@lease_expires_at", leaseExpiresAt);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<bool> CompleteAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var id = HostedJobQueueValidation.RequireId(jobId, nameof(jobId));
        var worker = HostedJobQueueValidation.RequireId(workerId, nameof(workerId));
        return await UpdateLeasedJobAsync(
                id,
                worker,
                now,
                """
                SET state = 'completed',
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = NULL,
                    error_code = NULL,
                    completed_at = @now,
                    updated_at = @now
                """,
                null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> FailAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        string errorCode,
        DateTimeOffset? retryAt,
        bool deadLetter,
        CancellationToken cancellationToken = default)
    {
        var id = HostedJobQueueValidation.RequireId(jobId, nameof(jobId));
        var worker = HostedJobQueueValidation.RequireId(workerId, nameof(workerId));
        var code = HostedJobQueueValidation.RequireName(errorCode, nameof(errorCode));
        var retry = retryAt?.ToUniversalTime();
        return await UpdateLeasedJobAsync(
                id,
                worker,
                now,
                """
                SET state = CASE
                        WHEN @dead_letter = 1 OR attempts >= max_attempts THEN 'dead_letter'
                        WHEN @retry_at IS NULL AND attempts >= max_attempts THEN 'dead_letter'
                        ELSE 'retrying'
                    END,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = CASE
                        WHEN @dead_letter = 1 OR attempts >= max_attempts THEN NULL
                        ELSE COALESCE(@retry_at, DATEADD(SECOND, CASE WHEN attempts <= 1 THEN 5 WHEN attempts = 2 THEN 30 ELSE 120 END, @now))
                    END,
                    error_code = @error_code,
                    completed_at = CASE
                        WHEN @dead_letter = 1 OR attempts >= max_attempts THEN @now
                        ELSE NULL
                    END,
                    updated_at = @now
                """,
                command =>
                {
                    command.Parameters.AddWithValue("@dead_letter", deadLetter);
                    command.Parameters.AddWithValue("@retry_at", (object?)retry ?? DBNull.Value);
                    command.Parameters.AddWithValue("@error_code", code);
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<HostedJobRecord?> GetAsync(
        HostedSharedScope scope,
        string jobId,
        CancellationToken cancellationToken = default)
    {
        var verified = HostedSharedScope.RequireVerified(scope, null);
        var id = HostedJobQueueValidation.RequireId(jobId, nameof(jobId));
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await SetScopeContextAsync(
                connection,
                verified.OrganizationId,
                verified.IsTrusted,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {JobColumns} FROM dbo.hosted_jobs WHERE job_id = @job_id;";
            command.Parameters.AddWithValue("@job_id", id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var job = ReadJob(reader);
            if (!verified.IsTrusted
                && (job.Trusted
                    || !string.Equals(job.OrganizationId, verified.OrganizationId, StringComparison.Ordinal)))
            {
                return null;
            }

            return job;
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<int> GetDepthAsync(
        HostedSharedScope scope,
        string queue,
        CancellationToken cancellationToken = default)
    {
        var metrics = await GetMetricsAsync(scope, queue, cancellationToken).ConfigureAwait(false);
        return metrics.Queued + metrics.Leased + metrics.Retrying;
    }

    public async Task<int> GetDeadLetterCountAsync(
        HostedSharedScope scope,
        string queue,
        CancellationToken cancellationToken = default)
    {
        var metrics = await GetMetricsAsync(scope, queue, cancellationToken).ConfigureAwait(false);
        return metrics.DeadLetter;
    }

    public async Task<HostedQueueMetrics> GetMetricsAsync(
        HostedSharedScope scope,
        string queue,
        CancellationToken cancellationToken = default)
    {
        var verified = HostedSharedScope.RequireVerified(scope, null);
        var queueName = HostedJobQueueValidation.RequireName(queue, nameof(queue));
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await SetScopeContextAsync(
                connection,
                verified.OrganizationId,
                verified.IsTrusted,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    SUM(CASE WHEN state = 'queued' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN state = 'leased' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN state = 'retrying' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN state = 'dead_letter' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN state = 'failed' THEN 1 ELSE 0 END),
                    MIN(CASE WHEN state IN ('queued','leased','retrying') THEN created_at END)
                FROM dbo.hosted_jobs
                WHERE queue = @queue;
                """;
            command.Parameters.AddWithValue("@queue", queueName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new HostedQueueMetrics(queueName, 0, 0, 0, 0, 0, null);
            }

            return new HostedQueueMetrics(
                queueName,
                reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
                reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
                reader.IsDBNull(5) ? null : reader.GetDateTimeOffset(5));
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task<int> RecoverExpiredLeasesAsync(
        HostedSharedScope scope,
        string queue,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verified = HostedSharedScope.RequireVerified(scope, null);
        var queueName = HostedJobQueueValidation.RequireName(queue, nameof(queue));
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await SetScopeContextAsync(
                connection,
                verified.OrganizationId,
                verified.IsTrusted,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE dbo.hosted_jobs
                SET state = CASE WHEN attempts >= max_attempts THEN 'dead_letter' ELSE 'retrying' END,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = CASE WHEN attempts >= max_attempts THEN NULL ELSE @now END,
                    error_code = CASE WHEN attempts >= max_attempts THEN 'lease_expired' ELSE error_code END,
                    completed_at = CASE WHEN attempts >= max_attempts THEN @now ELSE NULL END,
                    updated_at = @now
                WHERE queue = @queue
                  AND state = 'leased'
                  AND lease_expires_at <= @now;
                """;
            command.Parameters.AddWithValue("@queue", queueName);
            command.Parameters.AddWithValue("@now", now);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private async Task<bool> UpdateLeasedJobAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        string setClause,
        Action<SqlCommand>? configure,
        CancellationToken cancellationToken)
    {
        await using var connection = await HostedSqlConnectionHelpers
            .OpenAsync(_connectionFactory, cancellationToken)
            .ConfigureAwait(false);
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "hosted_worker_trusted", "1", cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE dbo.hosted_jobs
                {setClause}
                WHERE job_id = @job_id
                  AND state = 'leased'
                  AND lease_owner = @worker_id
                  AND lease_expires_at > @now;
                """;
            command.Parameters.AddWithValue("@job_id", jobId);
            command.Parameters.AddWithValue("@worker_id", workerId);
            command.Parameters.AddWithValue("@now", now);
            configure?.Invoke(command);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        finally
        {
            await HostedSqlConnectionHelpers.ClearContextsAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private static async Task<HostedJobRecord?> FindByIdempotencyKeyAsync(
        SqlConnection connection,
        string queue,
        string? organizationId,
        string key,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {JobColumns}
            FROM dbo.hosted_jobs
            WHERE queue = @queue
              AND idempotency_key = @idempotency_key
              AND ((organization_id IS NULL AND @organization_id IS NULL)
                   OR organization_id = @organization_id);
            """;
        command.Parameters.AddWithValue("@queue", queue);
        command.Parameters.AddWithValue("@organization_id", (object?)organizationId ?? DBNull.Value);
        command.Parameters.AddWithValue("@idempotency_key", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadJob(reader)
            : null;
    }

    private static async Task SetScopeContextAsync(
        SqlConnection connection,
        string? organizationId,
        bool trusted,
        CancellationToken cancellationToken)
    {
        await HostedSqlConnectionHelpers
            .SetContextAsync(connection, "organization_id", organizationId, cancellationToken)
            .ConfigureAwait(false);
        if (trusted)
        {
            await HostedSqlConnectionHelpers
                .SetContextAsync(connection, "hosted_worker_trusted", "1", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static HostedJobRecord ReadJob(SqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetBoolean(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetDateTimeOffset(10),
            reader.IsDBNull(11) ? null : reader.GetDateTimeOffset(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.GetDateTimeOffset(13),
            reader.GetDateTimeOffset(14),
            reader.IsDBNull(15) ? null : reader.GetDateTimeOffset(15));
}
