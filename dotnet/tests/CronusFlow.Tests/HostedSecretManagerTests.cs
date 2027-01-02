using System.Security.Cryptography;
using System.Text;
using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Secrets;
using Microsoft.Data.SqlClient;
using Xunit;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedSecretManagerTests
{
    private static HostedSecretManagerOptions Options(string keyId = "k1", byte[]? key = null) =>
        new(keyId, new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [keyId] = key ?? Enumerable.Range(1, 32).Select(value => (byte)value).ToArray(),
        });

    [Fact]
    public void Secret_names_parse_canonical_references_and_reject_invalid_input()
    {
        Assert.True(HostedSecretNames.TryGetEmbeddedOrganization("vault://email/org_a/conn_1", out var emailOrg));
        Assert.Equal("org_a", emailOrg);
        Assert.True(HostedSecretNames.TryGetEmbeddedOrganization("vault://webhooks/subscriptions/org_a/sub_1", out var hookOrg));
        Assert.Equal("org_a", hookOrg);
        Assert.True(HostedSecretNames.TryGetEmbeddedOrganization("vault://databases/org_a/db_1", out var dbOrg));
        Assert.Equal("org_a", dbOrg);
        Assert.True(HostedSecretNames.TryGetEmbeddedOrganization("vault://hosted/org_a/email/conn_1", out var hostedOrg));
        Assert.Equal("org_a", hostedOrg);
        Assert.False(HostedSecretNames.TryGetEmbeddedOrganization("vault://email/org_a", out _));
        Assert.Throws<HostedDataException>(() => HostedSecretNames.RequireName("../escape"));
        Assert.Throws<HostedDataException>(() => HostedSecretNames.RequireName("vault://email/org_a/con trol"));
        Assert.Throws<HostedDataException>(() => HostedSecretNames.ForTenant("org_b", "vault://email/org_a/conn_1"));
        Assert.Equal(
            "vault://hosted/org_a/email/conn_1",
            HostedSecretNames.ForTenant("org_a", "email/conn_1"));
    }

    [Fact]
    public void Secret_protector_round_trips_and_fails_on_tamper()
    {
        var options = Options();
        var plaintext = Encoding.UTF8.GetBytes("s3cr3t-value");
        var encrypted = HostedSecretProtector.Encrypt(options, "org_a", "email/conn_1", 1, plaintext);
        Assert.NotEqual(plaintext, encrypted.Ciphertext);
        Assert.Equal(plaintext, HostedSecretProtector.Decrypt(options, "org_a", "email/conn_1", 1, encrypted));

        var tampered = encrypted with { Ciphertext = (byte[])encrypted.Ciphertext.Clone() };
        tampered.Ciphertext[0] ^= 0x5A;
        var error = Assert.Throws<HostedDataException>(() =>
            HostedSecretProtector.Decrypt(options, "org_a", "email/conn_1", 1, tampered));
        Assert.Equal("secret_integrity_failed", error.Code);

        Assert.Throws<HostedDataException>(() =>
            HostedSecretProtector.Decrypt(options, "org_b", "email/conn_1", 1, encrypted));
    }

    [Fact]
    public void Export_and_log_exclusion_removes_secret_material()
    {
        Assert.True(HostedSecretExclusion.IsExcludedFromExport("vault://email/org_a/conn_1"));
        Assert.True(HostedSecretExclusion.IsExcludedFromExport("hosted-secret:abc"));
        Assert.False(HostedSecretExclusion.IsExcludedFromExport("project-title"));

        var filtered = HostedSecretExclusion.FilterForExport(new Dictionary<string, string?>
        {
            ["title"] = "Quarterly report",
            ["secret_reference"] = "vault://email/org_a/conn_1",
            ["reference"] = "vault://hosted/org_a/email/conn_1",
            ["note"] = "keep",
        });
        Assert.Equal("Quarterly report", filtered["title"]);
        Assert.Equal("keep", filtered["note"]);
        Assert.DoesNotContain(filtered.Keys, key => key.Contains("secret", StringComparison.Ordinal));
        Assert.DoesNotContain(filtered.Values, value => value.StartsWith("vault://", StringComparison.Ordinal));

        var redacted = HostedSecretExclusion.RedactJson("""
            {"name":"x","secretValue":"raw-value","nested":{"api_key":"abc","ok":"yes"},"ref":"vault://email/org_a/conn_1"}
            """);
        Assert.DoesNotContain("raw-value", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("vault://", redacted, StringComparison.Ordinal);
        Assert.Contains("yes", redacted, StringComparison.Ordinal);
    }

    [Phase3SqlServerFact]
    public async Task Secret_manager_encrypts_rotates_revokes_audits_and_isolates_tenants()
    {
        await using var scope = await HostedSecretSqlTestScope.CreateAsync();
        var manager = scope.CreateManager();
        var value = Encoding.UTF8.GetBytes("initial-provider-secret");

        var created = await manager.PutAsync("org_a", "email/conn_1", value, "admin_1");
        Assert.Equal(1, created.Version);
        Assert.Null(created.RevokedAt);
        Assert.DoesNotContain("initial-provider-secret", created.ToString(), StringComparison.Ordinal);

        var metadata = await manager.GetMetadataAsync("org_a", "email/conn_1");
        Assert.NotNull(metadata);
        Assert.Equal(1, metadata!.Version);
        Assert.DoesNotContain("initial-provider-secret", metadata.ToString(), StringComparison.Ordinal);

        using (var resolved = await manager.ResolveAsync("org_a", "email/conn_1"))
        {
            Assert.Equal(value, resolved.Value);
        }

        var wrongTenant = await Assert.ThrowsAsync<HostedDataException>(() =>
            manager.ResolveAsync("org_b", "email/conn_1"));
        Assert.Equal("secret_not_found", wrongTenant.Code);

        var referenceMismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
            manager.ResolveAsync("org_a", "vault://email/org_b/conn_1"));
        Assert.Equal("secret_tenant_mismatch", referenceMismatch.Code);

        var rotatedValue = Encoding.UTF8.GetBytes("rotated-provider-secret");
        var rotated = await manager.RotateAsync("org_a", "email/conn_1", rotatedValue, "admin_2");
        Assert.Equal(2, rotated.Version);
        Assert.NotNull(rotated.RotatedAt);
        using (var resolved = await manager.ResolveAsync("org_a", "email/conn_1"))
        {
            Assert.Equal(rotatedValue, resolved.Value);
        }

        var revoked = await manager.RevokeAsync("org_a", "email/conn_1", "admin_3");
        Assert.NotNull(revoked.RevokedAt);
        var revokedError = await Assert.ThrowsAsync<HostedDataException>(() =>
            manager.ResolveAsync("org_a", "email/conn_1"));
        Assert.Equal("secret_revoked", revokedError.Code);
        var revokedAgain = await manager.RevokeAsync("org_a", "email/conn_1", "admin_3");
        Assert.Equal(revoked.RevokedAt, revokedAgain.RevokedAt);

        var list = await manager.ListAsync("org_a", "admin_4");
        var listed = Assert.Single(list);
        Assert.Equal("email/conn_1", listed.Name);
        Assert.Equal(2, listed.Version);
        Assert.NotNull(listed.RevokedAt);

        var audit = await manager.ListAuditAsync("org_a", "email/conn_1");
        Assert.Contains(audit, item => item.Action == HostedSecretAuditActions.Put
            && item.Outcome == HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == HostedSecretAuditActions.Resolve
            && item.Outcome == HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == HostedSecretAuditActions.Rotate
            && item.Outcome == HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == HostedSecretAuditActions.Revoke
            && item.Outcome == HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == HostedSecretAuditActions.Resolve
            && item.Outcome == HostedSecretAuditOutcomes.Denied
            && item.ReasonCode == "secret_revoked");

        var orgBAudit = await manager.ListAuditAsync("org_b", "email/conn_1");
        Assert.Contains(orgBAudit, item => item.Outcome == HostedSecretAuditOutcomes.Failed
            && item.ReasonCode == "secret_not_found");
        var orgAAudit = await manager.ListAuditAsync("org_a", "vault://email/org_b/conn_1");
        Assert.Contains(orgAAudit, item => item.Outcome == HostedSecretAuditOutcomes.Denied
            && item.ReasonCode == "secret_tenant_mismatch");

        var missing = await Assert.ThrowsAsync<HostedDataException>(() =>
            manager.ResolveAsync("org_c", "email/missing"));
        Assert.Equal("secret_not_found", missing.Code);

        var conflict = await Assert.ThrowsAsync<HostedDataException>(() =>
            manager.PutAsync("org_a", "email/conn_1", Encoding.UTF8.GetBytes("x"), "admin_1"));
        Assert.Equal("secret_conflict", conflict.Code);

        var expiredCipher = await scope.ScalarAsync(
            "SELECT LEN(ciphertext) FROM dbo.hosted_tenant_secrets WHERE organization_id = N'org_a' AND secret_name = N'email/conn_1';");
        Assert.Equal(0, expiredCipher);
    }

    [Phase3SqlServerFact]
    public async Task Secret_table_rls_blocks_other_tenant_and_missing_context_for_application_role()
    {
        await using var scope = await HostedSecretSqlTestScope.CreateAsync();
        var manager = scope.CreateManager();
        await manager.PutAsync("org_a", "email/conn_1", Encoding.UTF8.GetBytes("value-a"), "admin_1");
        await manager.PutAsync("org_b", "email/conn_2", Encoding.UTF8.GetBytes("value-b"), "admin_1");
        var login = await scope.CreateTenantLoginAsync();

        await using var connection = new SqlConnection(scope.TenantConnectionString(login));
        await connection.OpenAsync();

        Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.hosted_tenant_secrets;"));
        await CronusFlowSqlServerTenantContext.SetAsync(
            connection,
            CronusFlowSqlServerTenantScope.FromVerifiedJob("org_a", "rls-test"));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.hosted_tenant_secrets;"));
        Assert.Equal(1, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.hosted_tenant_secrets WHERE organization_id = N'org_a';"));
        Assert.Equal(0, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.hosted_tenant_secrets WHERE organization_id = N'org_b';"));

        var blocked = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.hosted_tenant_secrets
                (secret_id, organization_id, secret_name, version, status, key_id, nonce, tag, ciphertext, created_at)
            VALUES
                (N'0000000000000000000000000000000000000000000000000000000000000000', N'org_b', N'email/evil',
                 1, N'active', N'k1', 0x000000000000000000000000, 0x00000000000000000000000000000000, 0x00, SYSDATETIMEOFFSET());
            """));
        Assert.Contains("block predicate", blocked.Message, StringComparison.OrdinalIgnoreCase);

        await CronusFlowSqlServerTenantContext.ClearAsync(connection);
        Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.hosted_tenant_secrets;"));
    }

    private static async Task<int> ScalarIntAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

internal sealed record HostedSecretRoleLogin(string Username, string Password);

internal sealed class HostedSecretSqlTestScope : IAsyncDisposable
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
    private readonly Phase3SqlServerTestSettings _settings;
    private readonly List<string> _logins = [];
    private bool _disposed;

    private HostedSecretSqlTestScope(
        Phase3SqlServerTestSettings settings,
        string database,
        CronusFlowSqlServerOptions ownerOptions)
    {
        _settings = settings;
        Database = database;
        OwnerOptions = ownerOptions;
    }

    public string Database { get; }

    public CronusFlowSqlServerOptions OwnerOptions { get; }

    public static async Task<HostedSecretSqlTestScope> CreateAsync()
    {
        var settings = Phase3SqlServerTestSettings.TryCreate()
            ?? throw new InvalidOperationException("SQL Server test settings are not configured.");
        var suffix = "_" + Guid.NewGuid().ToString("N");
        var maxPrefix = Math.Max(1, 80 - suffix.Length);
        var database = settings.DatabasePrefix[..Math.Min(settings.DatabasePrefix.Length, maxPrefix)] + suffix;
        await using (var master = new SqlConnection(ConnectionString(settings, "master", settings.Username, settings.Password)))
        {
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{database}];";
            await command.ExecuteNonQueryAsync();
        }

        var ownerOptions = new CronusFlowSqlServerOptions(
            settings.Host,
            settings.Port,
            database,
            settings.Username,
            settings.Password,
            encrypt: true,
            trustServerCertificate: true,
            pooling: true,
            maxPoolSize: 20,
            applicationName: "hosted-secret-test");
        await TenantAwareSecretManager.InitializeSchemaAsync(ownerOptions, environment: SecretEnv);
        return new HostedSecretSqlTestScope(settings, database, ownerOptions);
    }

    public TenantAwareSecretManager CreateManager()
    {
        var pool = new CronusFlowSqlServerTenantPool(
            OwnerOptions,
            "hosted-secret-test",
            maxConnections: 10,
            maxConnectionsPerTenant: 4);
        var options = new HostedSecretManagerOptions(
            "k1",
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["k1"] = Key });
        return new TenantAwareSecretManager(pool, options, environment: SecretEnv);
    }

    private static Func<string, string?> SecretEnv => key =>
        key == HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.SecretManager) ? "true" : null;

    public async Task<HostedSecretRoleLogin> CreateTenantLoginAsync()
    {
        var login = $"sfsec_{Guid.NewGuid():N}";
        var password = $"CronusFlow_Sec!{Guid.NewGuid():N}aa";
        await using (var master = new SqlConnection(ConnectionString(_settings, "master", _settings.Username, _settings.Password)))
        {
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText =
                $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;";
            await command.ExecuteNonQueryAsync();
        }

        _logins.Add(login);
        await using (var database = new SqlConnection(ConnectionString(_settings, Database, _settings.Username, _settings.Password)))
        {
            await database.OpenAsync();
            await using var command = database.CreateCommand();
            command.CommandText =
                $"""
                 CREATE USER [{login}] FOR LOGIN [{login}];
                 ALTER ROLE [storyforge_tenant_app] ADD MEMBER [{login}];
                 """;
            await command.ExecuteNonQueryAsync();
        }

        return new HostedSecretRoleLogin(login, password);
    }

    public string TenantConnectionString(HostedSecretRoleLogin login) =>
        ConnectionString(_settings, Database, login.Username, login.Password);

    public async Task<int> ScalarAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString(_settings, Database, _settings.Username, _settings.Password));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync() ?? 0);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SqlConnection.ClearAllPools();
        try
        {
            await using var master = new SqlConnection(ConnectionString(_settings, "master", _settings.Username, _settings.Password));
            await master.OpenAsync();
            await using (var command = master.CreateCommand())
            {
                command.CommandText =
                    $"""
                     IF DB_ID(N'{Database}') IS NOT NULL
                     BEGIN
                         ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                         DROP DATABASE [{Database}];
                     END
                     """;
                await command.ExecuteNonQueryAsync();
            }

            foreach (var login in _logins)
            {
                await using var dropLogin = master.CreateCommand();
                dropLogin.CommandText = $"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}];";
                await dropLogin.ExecuteNonQueryAsync();
            }
        }
        catch (SqlException)
        {
        }
    }

    private static string ConnectionString(
        Phase3SqlServerTestSettings settings,
        string database,
        string username,
        string password) =>
        new SqlConnectionStringBuilder
        {
            DataSource = settings.Port == 1433 ? settings.Host : $"{settings.Host},{settings.Port}",
            InitialCatalog = database,
            UserID = username,
            Password = password,
            Encrypt = true,
            TrustServerCertificate = true,
            Pooling = false,
            ConnectTimeout = 5,
        }.ConnectionString;
}
