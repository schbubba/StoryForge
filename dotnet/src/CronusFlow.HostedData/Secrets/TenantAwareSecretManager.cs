using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData.Scope;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.Secrets;

/// <summary>
/// Tenant-aware hosted secret manager backed by SQL Server with row-level
/// security on organization_id, AES-GCM encryption at rest and a persisted
/// audit trail. Secret values never appear in metadata, logs or audit rows.
/// </summary>
[HostedScopeRequired(HostedScopeKind.Tenant)]
public sealed class TenantAwareSecretManager : IHostedSecretManager, IHostedScopedRepository
{
    private readonly CronusFlowSqlServerTenantPool _pool;
    private readonly HostedSecretManagerOptions _options;
    private readonly IHostedSecretAuditSink? _auditSink;
    private readonly TimeProvider _time;

    public TenantAwareSecretManager(
        CronusFlowSqlServerTenantPool pool,
        HostedSecretManagerOptions options,
        IHostedSecretAuditSink? auditSink = null,
        TimeProvider? time = null,
        Func<string, string?>? environment = null)
    {
        HostedDataPlaneFlags.EnsureEnabled(HostedDataPlaneFlags.SecretManager, environment);
        _pool = pool ?? throw new ArgumentNullException(nameof(pool));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _auditSink = auditSink;
        _time = time ?? TimeProvider.System;
    }

    public HostedScope? LastVerifiedScope { get; private set; }

    public static bool IsSecretReference(string? value) => HostedSecretNames.IsSecretReference(value);

    public static readonly string SchemaTablesSql = """
        IF OBJECT_ID(N'dbo.hosted_tenant_secrets', N'U') IS NULL
        CREATE TABLE dbo.hosted_tenant_secrets
        (
            secret_id nvarchar(64) NOT NULL,
            organization_id nvarchar(450) NOT NULL,
            secret_name nvarchar(450) NOT NULL,
            version int NOT NULL,
            status nvarchar(16) NOT NULL,
            key_id nvarchar(64) NOT NULL,
            nonce varbinary(12) NOT NULL,
            tag varbinary(16) NOT NULL,
            ciphertext varbinary(max) NOT NULL,
            created_at datetimeoffset NOT NULL,
            rotated_at datetimeoffset NULL,
            revoked_at datetimeoffset NULL,
            updated_by nvarchar(128) NULL,
            CONSTRAINT pk_hosted_tenant_secrets PRIMARY KEY (secret_id),
            CONSTRAINT ck_hosted_tenant_secrets_version CHECK (version > 0),
            CONSTRAINT ck_hosted_tenant_secrets_status CHECK (status IN (N'active', N'revoked'))
        );
        """;

    public static readonly string SchemaAuditTableSql = """
        IF OBJECT_ID(N'dbo.hosted_tenant_secret_audit', N'U') IS NULL
        CREATE TABLE dbo.hosted_tenant_secret_audit
        (
            event_id nvarchar(64) NOT NULL,
            occurred_at datetimeoffset NOT NULL,
            organization_id nvarchar(450) NOT NULL,
            secret_name nvarchar(450) NOT NULL,
            action nvarchar(64) NOT NULL,
            outcome nvarchar(16) NOT NULL,
            actor_id nvarchar(128) NULL,
            reason_code nvarchar(64) NULL,
            CONSTRAINT pk_hosted_tenant_secret_audit PRIMARY KEY (event_id)
        );
        """;

    public static readonly string SchemaIndexesAndGrantsSql = """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_hosted_tenant_secrets_org' AND object_id = OBJECT_ID(N'dbo.hosted_tenant_secrets'))
            CREATE INDEX ix_hosted_tenant_secrets_org ON dbo.hosted_tenant_secrets (organization_id, secret_name);
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_hosted_tenant_secret_audit_org' AND object_id = OBJECT_ID(N'dbo.hosted_tenant_secret_audit'))
            CREATE INDEX ix_hosted_tenant_secret_audit_org
                ON dbo.hosted_tenant_secret_audit (organization_id, occurred_at);
        IF DATABASE_PRINCIPAL_ID(N'storyforge_tenant_app') IS NULL
            EXEC(N'CREATE ROLE storyforge_tenant_app;');
        GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.hosted_tenant_secrets TO storyforge_tenant_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.hosted_tenant_secret_audit TO storyforge_tenant_app;
        """;

    public static readonly string DropIsolationPolicySql = """
        IF OBJECT_ID(N'dbo.HostedSecretIsolationPolicy', N'SP') IS NOT NULL
            DROP SECURITY POLICY dbo.HostedSecretIsolationPolicy;
        """;

    public static readonly string CreateIsolationPolicySql = """
        CREATE SECURITY POLICY dbo.HostedSecretIsolationPolicy
            ADD FILTER PREDICATE dbo.fn_cronusflow_tenant_predicate([organization_id])
                ON dbo.hosted_tenant_secrets,
            ADD BLOCK PREDICATE dbo.fn_cronusflow_tenant_predicate([organization_id])
                ON dbo.hosted_tenant_secrets AFTER INSERT,
            ADD BLOCK PREDICATE dbo.fn_cronusflow_tenant_predicate([organization_id])
                ON dbo.hosted_tenant_secrets AFTER UPDATE,
            ADD FILTER PREDICATE dbo.fn_cronusflow_tenant_predicate([organization_id])
                ON dbo.hosted_tenant_secret_audit,
            ADD BLOCK PREDICATE dbo.fn_cronusflow_tenant_predicate([organization_id])
                ON dbo.hosted_tenant_secret_audit AFTER INSERT
            WITH (STATE = ON);
        """;

    /// <summary>
    /// Creates the managed secret tables, RLS policy and tenant role grants.
    /// The owner/migration role credentials must be supplied in pooling mode.
    /// </summary>
    public static async Task InitializeSchemaAsync(
        CronusFlowSqlServerOptions ownerOptions,
        CancellationToken cancellationToken = default,
        Func<string, string?>? environment = null)
    {
        HostedDataPlaneFlags.EnsureEnabled(HostedDataPlaneFlags.SecretManager, environment);
        ArgumentNullException.ThrowIfNull(ownerOptions);
        if (!ownerOptions.Pooling)
        {
            throw new HostedDataException(
                "InitializeSchemaAsync requires a pooled SQL Server options instance.",
                "secret_schema_pooling_required");
        }

        var pool = new CronusFlowSqlServerTenantPool(
            ownerOptions,
            "hosted-secret-schema",
            maxConnections: 1,
            maxConnectionsPerTenant: 1);
        var scope = CronusFlowSqlServerTenantScope.FromVerifiedJob("schema", "hosted-secret-schema");
        await using var session = await pool.OpenAsync(scope, null, cancellationToken)
            .ConfigureAwait(false);
        string? predicateExists;
        await using (var check = session.Connection.CreateCommand())
        {
            check.Transaction = session.Transaction;
            check.CommandText = "SELECT CASE WHEN OBJECT_ID(N'dbo.fn_cronusflow_tenant_predicate', N'FN') IS NULL THEN 0 ELSE 1 END;";
            predicateExists = Convert.ToString(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        if (predicateExists == "0")
        {
            await ExecuteAsync(
                session.Connection,
                session.Transaction,
                CronusFlowSqlServerSchemaObjects.PredicateFunctionSql,
                cancellationToken).ConfigureAwait(false);
        }

        await ExecuteAsync(session.Connection, session.Transaction, SchemaTablesSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(session.Connection, session.Transaction, SchemaAuditTableSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(session.Connection, session.Transaction, SchemaIndexesAndGrantsSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(session.Connection, session.Transaction, DropIsolationPolicySql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(session.Connection, session.Transaction, CreateIsolationPolicySql, cancellationToken)
            .ConfigureAwait(false);
        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<HostedSecretMetadata> PutAsync(
        string organizationId,
        string name,
        ReadOnlyMemory<byte> value,
        string? actorId,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var secretName = HostedSecretNames.RequireName(name);
        var actor = OptionalActor(actorId);
        await EnsureReferenceMatchesTenantAsync(
                org, secretName, actorId: actor, HostedSecretAuditActions.Put, cancellationToken)
            .ConfigureAwait(false);
        if (value.IsEmpty || value.Length > _options.MaxValueBytes)
        {
            throw new HostedDataException(
                $"A hosted secret value is required and must be at most {_options.MaxValueBytes} bytes.",
                "secret_value_invalid");
        }

        var now = _time.GetUtcNow();
        var scope = TenantScope(org, actor, "put");
        try
        {
            await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
            if (await SelectMetadataAsync(session.Connection, session.Transaction, org, secretName, cancellationToken)
                    .ConfigureAwait(false) is not null)
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await RecordAuditSeparateAsync(
                    org, secretName, HostedSecretAuditActions.Put,
                    HostedSecretAuditOutcomes.Failed, actor, "secret_conflict", cancellationToken)
                    .ConfigureAwait(false);
                throw new HostedDataException("The hosted secret already exists.", "secret_conflict");
            }

            var encrypted = HostedSecretProtector.Encrypt(
                _options, org, secretName, 1, value.ToArray());
            var metadata = new HostedSecretMetadata(org, secretName, 1, now, null, null);
            await using (var command = session.Connection.CreateCommand())
            {
                command.Transaction = session.Transaction;
                command.CommandText = """
                    INSERT INTO dbo.hosted_tenant_secrets
                        (secret_id, organization_id, secret_name, version, status, key_id, nonce, tag, ciphertext, created_at, updated_by)
                    VALUES
                        (@secret_id, @organization_id, @secret_name, @version, N'active', @key_id, @nonce, @tag, @ciphertext, @created_at, @updated_by);
                    INSERT INTO dbo.hosted_tenant_secret_audit
                        (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                    VALUES
                        (@event_id, @occurred_at, @organization_id, @secret_name, @action, @outcome, @actor_id, NULL);
                    """;
                command.Parameters.AddWithValue("@secret_id", SecretId(org, secretName));
                command.Parameters.AddWithValue("@organization_id", org);
                command.Parameters.AddWithValue("@secret_name", secretName);
                command.Parameters.AddWithValue("@version", metadata.Version);
                command.Parameters.AddWithValue("@key_id", encrypted.KeyId);
                command.Parameters.AddWithValue("@nonce", encrypted.Nonce);
                command.Parameters.AddWithValue("@tag", encrypted.Tag);
                command.Parameters.AddWithValue("@ciphertext", encrypted.Ciphertext);
                command.Parameters.AddWithValue("@created_at", now);
                command.Parameters.AddWithValue("@updated_by", (object?)actor ?? DBNull.Value);
                command.Parameters.AddWithValue("@event_id", AuditId());
                command.Parameters.AddWithValue("@occurred_at", now);
                command.Parameters.AddWithValue("@action", HostedSecretAuditActions.Put);
                command.Parameters.AddWithValue("@outcome", HostedSecretAuditOutcomes.Succeeded);
                command.Parameters.AddWithValue("@actor_id", (object?)actor ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            LastVerifiedScope = HostedScope.CreateTenant(org, "platform-control-plane", actor);
            await NotifySinkAsync(new HostedSecretAuditEvent(
                AuditId(), now, org, secretName, HostedSecretAuditActions.Put,
                HostedSecretAuditOutcomes.Succeeded, actor, null), cancellationToken).ConfigureAwait(false);
            return metadata;
        }
        catch (HostedDataException)
        {
            throw;
        }
        catch (SqlException exception)
        {
            if (exception.Number is 2627 or 2601)
            {
                throw new HostedDataException("The hosted secret already exists.", "secret_conflict");
            }

            throw new HostedDataException("The hosted secret could not be stored.", "secret_store_failed");
        }
    }

    public async Task<HostedSecretMetadata> RotateAsync(
        string organizationId,
        string name,
        ReadOnlyMemory<byte> newValue,
        string? actorId,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var secretName = HostedSecretNames.RequireName(name);
        var actor = OptionalActor(actorId);
        await EnsureReferenceMatchesTenantAsync(
                org, secretName, actorId: actor, HostedSecretAuditActions.Rotate, cancellationToken)
            .ConfigureAwait(false);
        if (newValue.IsEmpty || newValue.Length > _options.MaxValueBytes)
        {
            throw new HostedDataException(
                $"A hosted secret value is required and must be at most {_options.MaxValueBytes} bytes.",
                "secret_value_invalid");
        }

        var now = _time.GetUtcNow();
        var scope = TenantScope(org, actor, "rotate");
        await using (var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false))
        {
            var current = await SelectMetadataAsync(session.Connection, session.Transaction, org, secretName, cancellationToken)
                .ConfigureAwait(false);
            if (current is null)
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await RecordAuditSeparateAsync(
                    org, secretName, HostedSecretAuditActions.Rotate,
                    HostedSecretAuditOutcomes.Failed, actor, "secret_not_found", cancellationToken)
                    .ConfigureAwait(false);
                throw new HostedDataException("The hosted secret was not found.", "secret_not_found");
            }

            if (current.RevokedAt is not null)
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await RecordAuditSeparateAsync(
                    org, secretName, HostedSecretAuditActions.Rotate,
                    HostedSecretAuditOutcomes.Denied, actor, "secret_revoked", cancellationToken)
                    .ConfigureAwait(false);
                throw new HostedDataException("The hosted secret has been revoked.", "secret_revoked");
            }

            var nextVersion = current.Version + 1;
            var encrypted = HostedSecretProtector.Encrypt(
                _options, org, secretName, nextVersion, newValue.ToArray());
            var updated = current with { Version = nextVersion, RotatedAt = now };
            await using (var command = session.Connection.CreateCommand())
            {
                command.Transaction = session.Transaction;
                command.CommandText = """
                    UPDATE dbo.hosted_tenant_secrets
                    SET version = @version, key_id = @key_id, nonce = @nonce, tag = @tag,
                        ciphertext = @ciphertext, rotated_at = @rotated_at, updated_by = @updated_by
                    WHERE organization_id = @organization_id AND secret_name = @secret_name
                      AND version = @old_version AND status = N'active';
                    INSERT INTO dbo.hosted_tenant_secret_audit
                        (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                    VALUES
                        (@event_id, @occurred_at, @organization_id, @secret_name, @action, @outcome, @actor_id, NULL);
                    """;
                command.Parameters.AddWithValue("@version", nextVersion);
                command.Parameters.AddWithValue("@key_id", encrypted.KeyId);
                command.Parameters.AddWithValue("@nonce", encrypted.Nonce);
                command.Parameters.AddWithValue("@tag", encrypted.Tag);
                command.Parameters.AddWithValue("@ciphertext", encrypted.Ciphertext);
                command.Parameters.AddWithValue("@rotated_at", now);
                command.Parameters.AddWithValue("@updated_by", (object?)actor ?? DBNull.Value);
                command.Parameters.AddWithValue("@organization_id", org);
                command.Parameters.AddWithValue("@secret_name", secretName);
                command.Parameters.AddWithValue("@old_version", current.Version);
                command.Parameters.AddWithValue("@event_id", AuditId());
                command.Parameters.AddWithValue("@occurred_at", now);
                command.Parameters.AddWithValue("@action", HostedSecretAuditActions.Rotate);
                command.Parameters.AddWithValue("@outcome", HostedSecretAuditOutcomes.Succeeded);
                command.Parameters.AddWithValue("@actor_id", (object?)actor ?? DBNull.Value);
                var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (changed < 2)
                {
                    await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    throw new HostedDataException(
                        "The hosted secret changed concurrently; retry the rotation.",
                        "secret_conflict");
                }
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            LastVerifiedScope = HostedScope.CreateTenant(org, "platform-control-plane", actor);
            await NotifySinkAsync(new HostedSecretAuditEvent(
                AuditId(), now, org, secretName, HostedSecretAuditActions.Rotate,
                HostedSecretAuditOutcomes.Succeeded, actor, null), cancellationToken).ConfigureAwait(false);
            return updated;
        }
    }

    /// <summary>
    /// Stores a new version for a previously revoked secret and makes it
    /// active again. Used when a tenant clears a hosted provider credential
    /// and later sets a replacement.
    /// </summary>
    public async Task<HostedSecretMetadata> ReactivateAsync(
        string organizationId,
        string name,
        ReadOnlyMemory<byte> newValue,
        string? actorId,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var secretName = HostedSecretNames.RequireName(name);
        var actor = OptionalActor(actorId);
        await EnsureReferenceMatchesTenantAsync(
                org, secretName, actorId: actor, HostedSecretAuditActions.Reactivate, cancellationToken)
            .ConfigureAwait(false);
        if (newValue.IsEmpty || newValue.Length > _options.MaxValueBytes)
        {
            throw new HostedDataException(
                $"A hosted secret value is required and must be at most {_options.MaxValueBytes} bytes.",
                "secret_value_invalid");
        }

        var now = _time.GetUtcNow();
        var scope = TenantScope(org, actor, "reactivate");
        await using (var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false))
        {
            var current = await SelectMetadataAsync(session.Connection, session.Transaction, org, secretName, cancellationToken)
                .ConfigureAwait(false);
            if (current is null)
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await RecordAuditSeparateAsync(
                    org, secretName, HostedSecretAuditActions.Reactivate,
                    HostedSecretAuditOutcomes.Failed, actor, "secret_not_found", cancellationToken)
                    .ConfigureAwait(false);
                throw new HostedDataException("The hosted secret was not found.", "secret_not_found");
            }

            var nextVersion = current.Version + 1;
            var encrypted = HostedSecretProtector.Encrypt(
                _options, org, secretName, nextVersion, newValue.ToArray());
            var updated = current with { Version = nextVersion, RotatedAt = now, RevokedAt = null };
            await using (var command = session.Connection.CreateCommand())
            {
                command.Transaction = session.Transaction;
                command.CommandText = """
                    UPDATE dbo.hosted_tenant_secrets
                    SET version = @version, status = N'active', revoked_at = NULL,
                        key_id = @key_id, nonce = @nonce, tag = @tag,
                        ciphertext = @ciphertext, rotated_at = @rotated_at, updated_by = @updated_by
                    WHERE organization_id = @organization_id AND secret_name = @secret_name
                      AND version = @old_version AND status = N'revoked';
                    INSERT INTO dbo.hosted_tenant_secret_audit
                        (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                    VALUES
                        (@event_id, @occurred_at, @organization_id, @secret_name, @action, @outcome, @actor_id, NULL);
                    """;
                command.Parameters.AddWithValue("@version", nextVersion);
                command.Parameters.AddWithValue("@key_id", encrypted.KeyId);
                command.Parameters.AddWithValue("@nonce", encrypted.Nonce);
                command.Parameters.AddWithValue("@tag", encrypted.Tag);
                command.Parameters.AddWithValue("@ciphertext", encrypted.Ciphertext);
                command.Parameters.AddWithValue("@rotated_at", now);
                command.Parameters.AddWithValue("@updated_by", (object?)actor ?? DBNull.Value);
                command.Parameters.AddWithValue("@organization_id", org);
                command.Parameters.AddWithValue("@secret_name", secretName);
                command.Parameters.AddWithValue("@old_version", current.Version);
                command.Parameters.AddWithValue("@event_id", AuditId());
                command.Parameters.AddWithValue("@occurred_at", now);
                command.Parameters.AddWithValue("@action", HostedSecretAuditActions.Reactivate);
                command.Parameters.AddWithValue("@outcome", HostedSecretAuditOutcomes.Succeeded);
                command.Parameters.AddWithValue("@actor_id", (object?)actor ?? DBNull.Value);
                var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (changed < 2)
                {
                    await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    throw new HostedDataException(
                        "The hosted secret changed concurrently; retry the update.",
                        "secret_conflict");
                }
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            LastVerifiedScope = HostedScope.CreateTenant(org, "platform-control-plane", actor);
            await NotifySinkAsync(new HostedSecretAuditEvent(
                AuditId(), now, org, secretName, HostedSecretAuditActions.Reactivate,
                HostedSecretAuditOutcomes.Succeeded, actor, null), cancellationToken).ConfigureAwait(false);
            return updated;
        }
    }

    public async Task<HostedSecretMetadata> RevokeAsync(
        string organizationId,
        string name,
        string? actorId,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var secretName = HostedSecretNames.RequireName(name);
        var actor = OptionalActor(actorId);
        await EnsureReferenceMatchesTenantAsync(
                org, secretName, actorId: actor, HostedSecretAuditActions.Revoke, cancellationToken)
            .ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var scope = TenantScope(org, actor, "revoke");
        await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
        var current = await SelectMetadataAsync(session.Connection, session.Transaction, org, secretName, cancellationToken)
            .ConfigureAwait(false);
        if (current is null)
        {
            await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await RecordAuditSeparateAsync(
                org, secretName, HostedSecretAuditActions.Revoke,
                HostedSecretAuditOutcomes.Failed, actor, "secret_not_found", cancellationToken)
                .ConfigureAwait(false);
            throw new HostedDataException("The hosted secret was not found.", "secret_not_found");
        }

        if (current.RevokedAt is not null)
        {
            await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await RecordAuditSeparateAsync(
                org, secretName, HostedSecretAuditActions.Revoke,
                HostedSecretAuditOutcomes.Succeeded, actor, "already_revoked", cancellationToken)
                .ConfigureAwait(false);
            return current;
        }

        var emptyNonce = new byte[HostedSecretCiphertext.NonceSize];
        var emptyTag = new byte[HostedSecretCiphertext.TagSize];
        await using (var command = session.Connection.CreateCommand())
        {
            command.Transaction = session.Transaction;
            command.CommandText = """
                UPDATE dbo.hosted_tenant_secrets
                SET status = N'revoked', revoked_at = @revoked_at, ciphertext = @empty,
                    nonce = @nonce, tag = @tag, updated_by = @updated_by
                WHERE organization_id = @organization_id AND secret_name = @secret_name AND status = N'active';
                INSERT INTO dbo.hosted_tenant_secret_audit
                    (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                VALUES
                    (@event_id, @occurred_at, @organization_id, @secret_name, @action, @outcome, @actor_id, NULL);
                """;
            command.Parameters.AddWithValue("@revoked_at", now);
            command.Parameters.AddWithValue("@empty", Array.Empty<byte>());
            command.Parameters.AddWithValue("@nonce", emptyNonce);
            command.Parameters.AddWithValue("@tag", emptyTag);
            command.Parameters.AddWithValue("@updated_by", (object?)actor ?? DBNull.Value);
            command.Parameters.AddWithValue("@organization_id", org);
            command.Parameters.AddWithValue("@secret_name", secretName);
            command.Parameters.AddWithValue("@event_id", AuditId());
            command.Parameters.AddWithValue("@occurred_at", now);
            command.Parameters.AddWithValue("@action", HostedSecretAuditActions.Revoke);
            command.Parameters.AddWithValue("@outcome", HostedSecretAuditOutcomes.Succeeded);
            command.Parameters.AddWithValue("@actor_id", (object?)actor ?? DBNull.Value);
            var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (changed < 2)
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw new HostedDataException(
                    "The hosted secret changed concurrently; retry the revocation.",
                    "secret_conflict");
            }
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        LastVerifiedScope = HostedScope.CreateTenant(org, "platform-control-plane", actor);
        await NotifySinkAsync(new HostedSecretAuditEvent(
            AuditId(), now, org, secretName, HostedSecretAuditActions.Revoke,
            HostedSecretAuditOutcomes.Succeeded, actor, null), cancellationToken).ConfigureAwait(false);
        return current with { RevokedAt = now };
    }

    public async Task<ResolvedHostedSecret> ResolveAsync(
        string organizationId,
        string name,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var secretName = HostedSecretNames.RequireName(name);
        await EnsureReferenceMatchesTenantAsync(
                org, secretName, actorId: null, HostedSecretAuditActions.Resolve, cancellationToken)
            .ConfigureAwait(false);
        var scope = TenantScope(org, actorId: null, "resolve");
        await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
        var record = await SelectSecretAsync(session.Connection, session.Transaction, org, secretName, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await RecordAuditSeparateAsync(
                org, secretName, HostedSecretAuditActions.Resolve,
                HostedSecretAuditOutcomes.Failed, null, "secret_not_found", cancellationToken)
                .ConfigureAwait(false);
            throw new HostedDataException("The hosted secret was not found.", "secret_not_found");
        }

        if (record.Metadata.RevokedAt is not null)
        {
            await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await RecordAuditSeparateAsync(
                org, secretName, HostedSecretAuditActions.Resolve,
                HostedSecretAuditOutcomes.Denied, null, "secret_revoked", cancellationToken)
                .ConfigureAwait(false);
            throw new HostedDataException("The hosted secret has been revoked.", "secret_revoked");
        }

        var plaintext = HostedSecretProtector.Decrypt(
            _options, org, secretName, record.Metadata.Version, record.Ciphertext);
        await using (var command = session.Connection.CreateCommand())
        {
            command.Transaction = session.Transaction;
            command.CommandText = """
                INSERT INTO dbo.hosted_tenant_secret_audit
                    (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                VALUES
                    (@event_id, @occurred_at, @organization_id, @secret_name, @action, @outcome, NULL, NULL);
                """;
            command.Parameters.AddWithValue("@event_id", AuditId());
            command.Parameters.AddWithValue("@occurred_at", _time.GetUtcNow());
            command.Parameters.AddWithValue("@organization_id", org);
            command.Parameters.AddWithValue("@secret_name", secretName);
            command.Parameters.AddWithValue("@action", HostedSecretAuditActions.Resolve);
            command.Parameters.AddWithValue("@outcome", HostedSecretAuditOutcomes.Succeeded);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        LastVerifiedScope = HostedScope.CreateTenant(org, "background-worker");
        return new ResolvedHostedSecret(record.Metadata, plaintext);
    }

    public async Task<HostedSecretMetadata?> GetMetadataAsync(
        string organizationId,
        string name,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var secretName = HostedSecretNames.RequireName(name);
        var scope = TenantScope(org, actorId: null, "metadata");
        await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
        var metadata = await SelectMetadataAsync(session.Connection, session.Transaction, org, secretName, cancellationToken)
            .ConfigureAwait(false);
        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return metadata;
    }

    public async Task<IReadOnlyList<HostedSecretMetadata>> ListAsync(
        string organizationId,
        string? actorId,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var actor = HostedSecretNames.RequireActor(actorId);
        var scope = TenantScope(org, actor, "list");
        await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
        var results = new List<HostedSecretMetadata>();
        await using (var select = session.Connection.CreateCommand())
        {
            select.Transaction = session.Transaction;
            select.CommandText = """
                SELECT organization_id, secret_name, version, created_at, rotated_at, revoked_at
                FROM dbo.hosted_tenant_secrets
                WHERE organization_id = @organization_id
                ORDER BY secret_name;
                """;
            select.Parameters.AddWithValue("@organization_id", org);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(ReadMetadata(reader));
            }
        }

        await using (var audit = session.Connection.CreateCommand())
        {
            audit.Transaction = session.Transaction;
            audit.CommandText = """
                INSERT INTO dbo.hosted_tenant_secret_audit
                    (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                VALUES
                    (@event_id, @occurred_at, @organization_id, N'*', @action, @outcome, @actor_id, NULL);
                """;
            audit.Parameters.AddWithValue("@event_id", AuditId());
            audit.Parameters.AddWithValue("@occurred_at", _time.GetUtcNow());
            audit.Parameters.AddWithValue("@organization_id", org);
            audit.Parameters.AddWithValue("@action", HostedSecretAuditActions.List);
            audit.Parameters.AddWithValue("@outcome", HostedSecretAuditOutcomes.Succeeded);
            audit.Parameters.AddWithValue("@actor_id", actor);
            await audit.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        LastVerifiedScope = HostedScope.CreateTenant(org, "platform-control-plane", actor);
        return results;
    }

    /// <summary>Reads persisted audit events for one tenant without any secret values.</summary>
    public async Task<IReadOnlyList<HostedSecretAuditView>> ListAuditAsync(
        string organizationId,
        string? secretName,
        CancellationToken cancellationToken = default)
    {
        var org = HostedSecretNames.RequireOrganizationId(organizationId);
        var filter = string.IsNullOrWhiteSpace(secretName) ? null : HostedSecretNames.RequireName(secretName);
        var scope = TenantScope(org, actorId: null, "audit");
        await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
        var results = new List<HostedSecretAuditView>();
        await using (var select = session.Connection.CreateCommand())
        {
            select.Transaction = session.Transaction;
            select.CommandText = filter is null
                ? """
                  SELECT event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code
                  FROM dbo.hosted_tenant_secret_audit
                  WHERE organization_id = @organization_id
                  ORDER BY occurred_at, event_id;
                  """
                : """
                  SELECT event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code
                  FROM dbo.hosted_tenant_secret_audit
                  WHERE organization_id = @organization_id AND secret_name = @secret_name
                  ORDER BY occurred_at, event_id;
                  """;
            select.Parameters.AddWithValue("@organization_id", org);
            if (filter is not null)
            {
                select.Parameters.AddWithValue("@secret_name", filter);
            }

            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(new HostedSecretAuditView(
                    reader.GetString(0),
                    reader.GetFieldValue<DateTimeOffset>(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            }
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return results;
    }

    private async Task EnsureReferenceMatchesTenantAsync(
        string organizationId,
        string secretName,
        string? actorId,
        string action,
        CancellationToken cancellationToken)
    {
        if (!HostedSecretNames.TryGetEmbeddedOrganization(secretName, out var embedded))
        {
            return;
        }

        if (string.Equals(embedded, organizationId, StringComparison.Ordinal))
        {
            return;
        }

        await RecordAuditSeparateAsync(
                organizationId,
                secretName,
                action,
                HostedSecretAuditOutcomes.Denied,
                actorId,
                "secret_tenant_mismatch",
                cancellationToken)
            .ConfigureAwait(false);
        throw new HostedDataException(
            "The secret reference belongs to a different organization.",
            "secret_tenant_mismatch");
    }

    private CronusFlowSqlServerTenantScope TenantScope(string organizationId, string? actorId, string jobSuffix)
    {
        var jobId = "hosted-secret-" + jobSuffix;
        return CronusFlowSqlServerTenantScope.FromVerifiedJob(organizationId, jobId, actorId);
    }

    private static string? OptionalActor(string? actorId) =>
        actorId is null ? null : HostedSecretNames.RequireActor(actorId);

    private static string SecretId(string organizationId, string secretName) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{organizationId}\n{secretName}")))
            .ToLowerInvariant();

    private static string AuditId() => "hsa_" + Guid.NewGuid().ToString("N");

    private async Task RecordAuditSeparateAsync(
        string organizationId,
        string secretName,
        string action,
        string outcome,
        string? actorId,
        string? reasonCode,
        CancellationToken cancellationToken)
    {
        try
        {
            var scope = TenantScope(organizationId, actorId, "audit");
            await using var session = await _pool.OpenAsync(scope, null, cancellationToken).ConfigureAwait(false);
            await using (var command = session.Connection.CreateCommand())
            {
                command.Transaction = session.Transaction;
                command.CommandText = """
                    INSERT INTO dbo.hosted_tenant_secret_audit
                        (event_id, occurred_at, organization_id, secret_name, action, outcome, actor_id, reason_code)
                    VALUES
                        (@event_id, @occurred_at, @organization_id, @secret_name, @action, @outcome, @actor_id, @reason_code);
                    """;
                command.Parameters.AddWithValue("@event_id", AuditId());
                command.Parameters.AddWithValue("@occurred_at", _time.GetUtcNow());
                command.Parameters.AddWithValue("@organization_id", organizationId);
                command.Parameters.AddWithValue("@secret_name", secretName);
                command.Parameters.AddWithValue("@action", action);
                command.Parameters.AddWithValue("@outcome", outcome);
                command.Parameters.AddWithValue("@actor_id", (object?)actorId ?? DBNull.Value);
                command.Parameters.AddWithValue("@reason_code", (object?)reasonCode ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException)
        {
            // Failure audit is best-effort and must not mask the fail-closed error.
        }
        catch (HostedDataException)
        {
        }
    }

    private async Task NotifySinkAsync(HostedSecretAuditEvent audit, CancellationToken cancellationToken)
    {
        if (_auditSink is not null)
        {
            await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<HostedSecretMetadata?> SelectMetadataAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string organizationId,
        string secretName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, secret_name, version, created_at, rotated_at, revoked_at
            FROM dbo.hosted_tenant_secrets
            WHERE organization_id = @organization_id AND secret_name = @secret_name;
            """;
        command.Parameters.AddWithValue("@organization_id", organizationId);
        command.Parameters.AddWithValue("@secret_name", secretName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadMetadata(reader) : null;
    }

    private static async Task<HostedSecretRecord?> SelectSecretAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string organizationId,
        string secretName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, secret_name, version, created_at, rotated_at, revoked_at,
                   key_id, nonce, tag, ciphertext
            FROM dbo.hosted_tenant_secrets
            WHERE organization_id = @organization_id AND secret_name = @secret_name;
            """;
        command.Parameters.AddWithValue("@organization_id", organizationId);
        command.Parameters.AddWithValue("@secret_name", secretName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var metadata = ReadMetadata(reader);
        return new HostedSecretRecord(
            metadata,
            new HostedSecretCiphertext(
                reader.GetString(6),
                (byte[])reader[7],
                (byte[])reader[8],
                (byte[])reader[9]));
    }

    private static HostedSecretMetadata ReadMetadata(SqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetFieldValue<DateTimeOffset>(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));

    private static async Task ExecuteAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record HostedSecretRecord(
        HostedSecretMetadata Metadata,
        HostedSecretCiphertext Ciphertext);
}
