using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData.Scope;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.State;

/// <summary>
/// Own schema version and idempotent table initialization for shared hosted
/// state. Tables are keyed by explicit scope kind/id and never contain prompts,
/// secrets or raw provider content.
/// </summary>
public static class HostedSharedStateSchema
{
    public const int SchemaVersion = 1;

    private const string Bin2 = "Latin1_General_100_BIN2";

    public static readonly string[] TableNames =
    [
        "hosted_shared_idempotency_keys",
        "hosted_shared_rate_limits",
        "hosted_shared_oauth_states",
        "hosted_shared_leases",
        "hosted_shared_merge_events",
        "hosted_shared_admission_slots",
    ];

    public static async Task InitializeAsync(
        CronusFlowSqlServerOptions options,
        CancellationToken cancellationToken = default,
        Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var anyFeatureEnabled = HostedSharedStateFlags.Features.Any(feature =>
            HostedSharedStateFlags.IsEnabled(feature, environment));
        if (!anyFeatureEnabled && !HostedDataPlaneFlags.IsEnabled(HostedDataPlaneFlags.SharedState, environment))
        {
            throw new HostedDataException(
                "Hosted shared state is disabled by feature flags.",
                "hosted_shared_state_disabled");
        }

        var database = new HostedSharedStateDatabase(options);
        await using var session = await database
            .OpenAsync(HostedSharedScope.ServerTrusted("schema"), cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using (var versionCommand = HostedSharedStateDatabase.Command(session, """
                IF OBJECT_ID(N'dbo.hosted_shared_schema', N'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.hosted_shared_schema (
                        id int NOT NULL CONSTRAINT pk_hosted_shared_schema PRIMARY KEY CHECK (id = 1),
                        version int NOT NULL
                    );
                    INSERT INTO dbo.hosted_shared_schema (id, version) VALUES (1, @version);
                END
                """))
            {
                versionCommand.Parameters.AddWithValue("@version", SchemaVersion);
                await versionCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var readVersion = HostedSharedStateDatabase.Command(
                session,
                "SELECT version FROM dbo.hosted_shared_schema WHERE id = 1;"))
            {
                var value = await readVersion.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is not int version || version != SchemaVersion)
                {
                    throw new HostedDataException(
                        "The hosted shared-state schema version is not supported.",
                        "shared_state_schema_version_unsupported");
                }
            }

            foreach (var ddl in Statements)
            {
                await using var command = HostedSharedStateDatabase.Command(session, ddl);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            throw new HostedDataException(
                $"Could not initialize the hosted shared-state schema: {exception.Message}",
                "shared_state_schema_failed");
        }
    }

    private static readonly string[] Statements =
    [
        $"""
        IF OBJECT_ID(N'dbo.hosted_shared_idempotency_keys', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.hosted_shared_idempotency_keys (
                scope_kind nvarchar(8) COLLATE {Bin2} NOT NULL,
                scope_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                idempotency_key nvarchar(128) COLLATE {Bin2} NOT NULL,
                request_fingerprint nvarchar(512) COLLATE {Bin2} NOT NULL,
                state nvarchar(16) COLLATE {Bin2} NOT NULL,
                claim_owner nvarchar(128) COLLATE {Bin2} NOT NULL,
                response_status int NULL,
                response_content_type nvarchar(256) COLLATE {Bin2} NULL,
                response_location nvarchar(512) COLLATE {Bin2} NULL,
                response_body varbinary(max) NULL,
                response_etag nvarchar(128) COLLATE {Bin2} NULL,
                created_at datetimeoffset(7) NOT NULL,
                updated_at datetimeoffset(7) NOT NULL,
                expires_at datetimeoffset(7) NOT NULL,
                lease_expires_at datetimeoffset(7) NOT NULL,
                CONSTRAINT pk_hosted_shared_idempotency_keys
                    PRIMARY KEY (scope_kind, scope_id, idempotency_key),
                CONSTRAINT ck_hosted_shared_idempotency_scope
                    CHECK (scope_kind IN (N'tenant', N'trusted')),
                CONSTRAINT ck_hosted_shared_idempotency_state
                    CHECK (state IN (N'in_progress', N'completed')),
                CONSTRAINT ck_hosted_shared_idempotency_response
                    CHECK (state = N'in_progress' OR response_status BETWEEN 100 AND 599)
            );
            CREATE INDEX ix_hosted_shared_idempotency_expiry
                ON dbo.hosted_shared_idempotency_keys (expires_at);
        END
        """,
        $"""
        IF OBJECT_ID(N'dbo.hosted_shared_rate_limits', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.hosted_shared_rate_limits (
                scope_kind nvarchar(8) COLLATE {Bin2} NOT NULL,
                scope_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                policy nvarchar(64) COLLATE {Bin2} NOT NULL,
                bucket_hash varbinary(32) NOT NULL,
                window_start datetimeoffset(7) NOT NULL,
                window_seconds int NOT NULL,
                request_count int NOT NULL,
                rejected_count int NOT NULL,
                updated_at datetimeoffset(7) NOT NULL,
                expires_at datetimeoffset(7) NOT NULL,
                CONSTRAINT pk_hosted_shared_rate_limits
                    PRIMARY KEY (scope_kind, scope_id, policy, bucket_hash),
                CONSTRAINT ck_hosted_shared_rate_limit_scope
                    CHECK (scope_kind IN (N'tenant', N'trusted')),
                CONSTRAINT ck_hosted_shared_rate_limit_window
                    CHECK (window_seconds BETWEEN 1 AND 3600),
                CONSTRAINT ck_hosted_shared_rate_limit_counts
                    CHECK (request_count >= 0 AND rejected_count >= 0)
            );
            CREATE INDEX ix_hosted_shared_rate_limit_expiry
                ON dbo.hosted_shared_rate_limits (expires_at);
        END
        """,
        $"""
        IF OBJECT_ID(N'dbo.hosted_shared_oauth_states', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.hosted_shared_oauth_states (
                scope_kind nvarchar(8) COLLATE {Bin2} NOT NULL,
                scope_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                state_hash varbinary(32) NOT NULL,
                provider nvarchar(64) COLLATE {Bin2} NOT NULL,
                user_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                redirect_uri nvarchar(512) COLLATE {Bin2} NOT NULL,
                callback_origin nvarchar(256) COLLATE {Bin2} NOT NULL,
                return_route nvarchar(512) COLLATE {Bin2} NOT NULL,
                nonce nvarchar(128) COLLATE {Bin2} NOT NULL,
                code_verifier nvarchar(256) COLLATE {Bin2} NOT NULL,
                created_at datetimeoffset(7) NOT NULL,
                expires_at datetimeoffset(7) NOT NULL,
                consumed_at datetimeoffset(7) NULL,
                CONSTRAINT pk_hosted_shared_oauth_states
                    PRIMARY KEY (scope_kind, scope_id, state_hash),
                CONSTRAINT ck_hosted_shared_oauth_scope
                    CHECK (scope_kind IN (N'tenant', N'trusted'))
            );
            CREATE INDEX ix_hosted_shared_oauth_expiry
                ON dbo.hosted_shared_oauth_states (expires_at);
        END
        """,
        $"""
        IF OBJECT_ID(N'dbo.hosted_shared_leases', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.hosted_shared_leases (
                scope_kind nvarchar(8) COLLATE {Bin2} NOT NULL,
                scope_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                resource_type nvarchar(64) COLLATE {Bin2} NOT NULL,
                resource_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                owner_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                acquired_at datetimeoffset(7) NOT NULL,
                expires_at datetimeoffset(7) NOT NULL,
                updated_at datetimeoffset(7) NOT NULL,
                CONSTRAINT pk_hosted_shared_leases
                    PRIMARY KEY (scope_kind, scope_id, resource_type, resource_id),
                CONSTRAINT ck_hosted_shared_lease_scope
                    CHECK (scope_kind IN (N'tenant', N'trusted'))
            );
            CREATE INDEX ix_hosted_shared_leases_expiry
                ON dbo.hosted_shared_leases (expires_at);
        END
        """,
        $"""
        IF OBJECT_ID(N'dbo.hosted_shared_merge_events', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.hosted_shared_merge_events (
                scope_kind nvarchar(8) COLLATE {Bin2} NOT NULL,
                scope_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                event_type nvarchar(64) COLLATE {Bin2} NOT NULL,
                event_key nvarchar(128) COLLATE {Bin2} NOT NULL,
                state nvarchar(16) COLLATE {Bin2} NOT NULL,
                owner_id nvarchar(128) COLLATE {Bin2} NULL,
                lease_expires_at datetimeoffset(7) NULL,
                result_code nvarchar(64) COLLATE {Bin2} NULL,
                created_at datetimeoffset(7) NOT NULL,
                updated_at datetimeoffset(7) NOT NULL,
                completed_at datetimeoffset(7) NULL,
                CONSTRAINT pk_hosted_shared_merge_events
                    PRIMARY KEY (scope_kind, scope_id, event_type, event_key),
                CONSTRAINT ck_hosted_shared_merge_scope
                    CHECK (scope_kind IN (N'tenant', N'trusted')),
                CONSTRAINT ck_hosted_shared_merge_state
                    CHECK (state IN (N'claimed', N'completed', N'failed'))
            );
            CREATE INDEX ix_hosted_shared_merge_completed
                ON dbo.hosted_shared_merge_events (completed_at);
        END
        """,
        $"""
        IF OBJECT_ID(N'dbo.hosted_shared_admission_slots', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.hosted_shared_admission_slots (
                scope_kind nvarchar(8) COLLATE {Bin2} NOT NULL,
                scope_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                pool nvarchar(64) COLLATE {Bin2} NOT NULL,
                slot_index int NOT NULL,
                owner_id nvarchar(128) COLLATE {Bin2} NOT NULL,
                admission_id nvarchar(64) COLLATE {Bin2} NOT NULL,
                acquired_at datetimeoffset(7) NOT NULL,
                expires_at datetimeoffset(7) NOT NULL,
                updated_at datetimeoffset(7) NOT NULL,
                CONSTRAINT pk_hosted_shared_admission_slots
                    PRIMARY KEY (scope_kind, scope_id, pool, slot_index),
                CONSTRAINT ck_hosted_shared_admission_scope
                    CHECK (scope_kind IN (N'tenant', N'trusted')),
                CONSTRAINT ck_hosted_shared_admission_slot
                    CHECK (slot_index BETWEEN 1 AND 1000)
            );
            CREATE INDEX ix_hosted_shared_admission_expiry
                ON dbo.hosted_shared_admission_slots (expires_at);
        END
        """,
    ];
}
