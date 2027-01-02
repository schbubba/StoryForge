using System.Globalization;
using System.Text.Json.Nodes;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Providers;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using CronusFlow.RawStore.SqlServer;
using Microsoft.Data.SqlClient;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedExportProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "cronusflow-hosted-provider-tests",
        Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = Enumerable.Repeat((byte)13, 32).ToArray();

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Phase3SqlServerFact]
    public async Task Reporting_sql_module_provider_exports_and_restores_only_one_tenant()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        await CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase.InitializeAsync(
            scope.OwnerOptions,
            CancellationToken.None);
        var timestamp = "2027-01-01T00:00:00.0000000+00:00";
        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SetContextAsync(owner, "org_a");
            await ExecuteAsync(
                owner,
                """
                INSERT INTO dbo.report_definitions
                    (organization_id, report_key, created_at, updated_at, archived_at)
                VALUES
                    (N'org_a', N'rep_a1', @timestamp, @timestamp, NULL),
                    (N'org_a', N'rep_a2', @timestamp, @timestamp, NULL);
                """,
                ("@timestamp", timestamp));
            await SetContextAsync(owner, "org_b");
            await ExecuteAsync(
                owner,
                """
                INSERT INTO dbo.report_definitions
                    (organization_id, report_key, created_at, updated_at, archived_at)
                VALUES (N'org_b', N'rep_b1', @timestamp, @timestamp, NULL);
                """,
                ("@timestamp", timestamp));
        }

        var storage = CreateStorage();
        var provider = HostedModuleExportProviders.CreateReporting(
            () => new SqlConnection(scope.OwnerOptions.CreateConnectionString()));
        var service = new HostedTenantExportService(
            storage,
            [provider],
            CreateExportOptions(),
            time: TimeProvider.System);
        var exported = await service.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        Assert.Equal("reporting", exported.Manifest.Stores.Single().StoreName);
        Assert.Equal(2, exported.Manifest.Stores.Single().RecordCount);

        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SetContextAsync(owner, "org_a");
            await ExecuteAsync(
                owner,
                "DELETE FROM dbo.report_definitions WHERE organization_id = N'org_a';");
        }

        var restoreService = new HostedTenantExportService(
            storage,
            [HostedModuleExportProviders.CreateReporting(
                () => new SqlConnection(scope.OwnerOptions.CreateConnectionString()))],
            CreateExportOptions(),
            time: TimeProvider.System);
        var restored = await restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey),
            CancellationToken.None);
        Assert.True(restored.Restored);
        Assert.Equal(2, restored.RecordsRestored);

        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SetContextAsync(owner, "org_a");
            Assert.Equal(
                2,
                await ScalarIntAsync(
                    owner,
                    "SELECT COUNT(*) FROM dbo.report_definitions WHERE organization_id = N'org_a';"));
            await SetContextAsync(owner, "org_b");
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    owner,
                    "SELECT COUNT(*) FROM dbo.report_definitions WHERE organization_id = N'org_b';"));
        }

        var crossTenant = await Assert.ThrowsAsync<HostedDataException>(() =>
            provider.StageRestoreAsync(
                new HostedTenantExportStoreSnapshot(
                    "reporting",
                    "1",
                    [
                        new HostedTenantExportRecord(
                            "report_definitions",
                            "org_b|rep_b1",
                            """{"organization_id":"org_b","report_key":"rep_b1","created_at":"2027-01-01T00:00:00.0000000+00:00","updated_at":"2027-01-01T00:00:00.0000000+00:00","archived_at":null}"""),
                    ],
                    []),
                "acct_a",
                "org_a",
                CancellationToken.None));
        Assert.Equal("restore_tenant_mismatch", crossTenant.Code);
    }

    [Phase3SqlServerFact]
    public async Task Organization_sql_module_provider_exports_and_restores_only_one_tenant()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var settings = Phase3SqlServerTestSettings.TryCreate()!;
        var organizationOptions = new CronusFlow.Organization.Data.SqlServer.OrganizationSqlServerOptions(
            settings.Host,
            settings.Port,
            scope.Database,
            settings.Username,
            settings.Password,
            encrypt: true,
            trustServerCertificate: true);
        await CronusFlow.Organization.Data.SqlServer.OrganizationSqlServerModuleDatabase.InitializeAsync(
            organizationOptions,
            CancellationToken.None);
        var timestamp = "2027-01-01T00:00:00.0000000+00:00";
        await using (var owner = await scope.OpenOwnerAsync())
        {
            foreach (var table in HostedModuleTableAllowlists.Organization)
            {
                Assert.Equal(
                    1,
                    await ScalarIntAsync(
                        owner,
                        $"""
                        SELECT CASE WHEN EXISTS (
                            SELECT 1 FROM sys.tables AS t
                            JOIN sys.columns AS c ON c.object_id = t.object_id
                            WHERE t.name = N'{table}' AND c.name = N'organization_id') THEN 1 ELSE 0 END;
                        """));
            }

            await SetContextAsync(owner, "org_a");
            await ExecuteAsync(
                owner,
                """
                INSERT INTO dbo.organizations
                    (organization_id, display_name, legal_name, description, organization_kind,
                     status, timezone, default_locale, created_at, updated_at, row_version)
                VALUES
                    (N'org_a', N'Tenant A', NULL, NULL, N'company',
                     N'active', NULL, NULL, @timestamp, @timestamp, 1);
                """,
                ("@timestamp", timestamp));
            await ExecuteAsync(
                owner,
                """
                INSERT INTO dbo.organization_units
                    (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                     code, description, status, effective_from, effective_to,
                     source_template_version_id, source_template_element_key,
                     created_at, updated_at, row_version)
                VALUES
                    (N'unit_a1', N'org_a', NULL, N'team', N'Unit A', N'unit a',
                     N'unit-a', NULL, N'active', N'2027-01-01', NULL, NULL, NULL,
                     @timestamp, @timestamp, 1);
                """,
                ("@timestamp", timestamp));
            await SetContextAsync(owner, "org_b");
            await ExecuteAsync(
                owner,
                """
                INSERT INTO dbo.organizations
                    (organization_id, display_name, legal_name, description, organization_kind,
                     status, timezone, default_locale, created_at, updated_at, row_version)
                VALUES
                    (N'org_b', N'Tenant B', NULL, NULL, N'company',
                     N'active', NULL, NULL, @timestamp, @timestamp, 1);
                """,
                ("@timestamp", timestamp));
            await ExecuteAsync(
                owner,
                """
                INSERT INTO dbo.organization_units
                    (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                     code, description, status, effective_from, effective_to,
                     source_template_version_id, source_template_element_key,
                     created_at, updated_at, row_version)
                VALUES
                    (N'unit_b1', N'org_b', NULL, N'team', N'Unit B', N'unit b',
                     N'unit-b', NULL, N'active', N'2027-01-01', NULL, NULL, NULL,
                     @timestamp, @timestamp, 1);
                """,
                ("@timestamp", timestamp));
        }

        var storage = CreateStorage();
        var provider = HostedModuleExportProviders.CreateOrganization(
            () => new SqlConnection(scope.OwnerOptions.CreateConnectionString()));
        var service = new HostedTenantExportService(
            storage,
            [provider],
            CreateExportOptions(),
            time: TimeProvider.System);
        var exported = await service.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        var store = exported.Manifest.Stores.Single();
        Assert.Equal("organization", store.StoreName);
        Assert.Equal(2, store.RecordCount);
        Assert.DoesNotContain(
            "organization_sync_outbox",
            HostedModuleTableAllowlists.Organization,
            StringComparer.OrdinalIgnoreCase);

        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SetContextAsync(owner, "org_a");
            await ExecuteAsync(
                owner,
                "DELETE FROM dbo.organization_units WHERE organization_id = N'org_a';");
            await ExecuteAsync(
                owner,
                "DELETE FROM dbo.organizations WHERE organization_id = N'org_a';");
        }

        var restoreService = new HostedTenantExportService(
            storage,
            [HostedModuleExportProviders.CreateOrganization(
                () => new SqlConnection(scope.OwnerOptions.CreateConnectionString()))],
            CreateExportOptions(),
            time: TimeProvider.System);
        var restored = await restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey),
            CancellationToken.None);
        Assert.True(restored.Restored);
        Assert.Equal(2, restored.RecordsRestored);

        await using (var owner = await scope.OpenOwnerAsync())
        {
            await SetContextAsync(owner, "org_a");
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    owner,
                    "SELECT COUNT(*) FROM dbo.organizations WHERE organization_id = N'org_a';"));
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    owner,
                    "SELECT COUNT(*) FROM dbo.organization_units WHERE organization_id = N'org_a';"));
            await SetContextAsync(owner, "org_b");
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    owner,
                    "SELECT COUNT(*) FROM dbo.organizations WHERE organization_id = N'org_b';"));
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    owner,
                    "SELECT COUNT(*) FROM dbo.organization_units WHERE organization_id = N'org_b';"));
        }

        Assert.Contains(
            HostedModuleExportProviders.CreateAll(_ => new SqlConnection(
                    scope.OwnerOptions.CreateConnectionString())),
            candidate => candidate.StoreName == "organization");
    }

    [RawStoreSqlServerFact]
    public async Task Raw_store_provider_exports_and_restores_only_one_tenant()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var endpoint = await scope.CreateRoleLoginForDatabaseAsync(
            "storyforge_raw_tenant_app",
            platformDatabase: false);
        var options = new RawStoreSqlServerOptions(scope.Options.Platform, endpoint);
        var timestamp = "2027-01-01T00:00:00.0000000+00:00";
        await using (var session = await RawStoreScopedSession.OpenAsync(
                         options,
                         RawStoreTenantScope.FromPlatformScope(new PlatformModuleScope("acct_a", "org_a")),
                         CancellationToken.None))
        {
            await RawStoreSqlData.InsertRowsAsync(
                session.Connection,
                session.Transaction,
                "projects",
                [ProjectRow("org_a", "proj_a", "Project A", timestamp)],
                CancellationToken.None);
            await session.CommitAsync(CancellationToken.None);
        }

        await using (var session = await RawStoreScopedSession.OpenAsync(
                         options,
                         RawStoreTenantScope.FromPlatformScope(new PlatformModuleScope("acct_a", "org_b")),
                         CancellationToken.None))
        {
            await RawStoreSqlData.InsertRowsAsync(
                session.Connection,
                session.Transaction,
                "projects",
                [ProjectRow("org_b", "proj_b", "Project B", timestamp)],
                CancellationToken.None);
            await session.CommitAsync(CancellationToken.None);
        }

        var storage = CreateStorage();
        var provider = new HostedRawStoreExportProvider(options, storage);
        var service = new HostedTenantExportService(
            storage,
            [provider],
            CreateExportOptions(),
            time: TimeProvider.System);
        var exported = await service.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        Assert.Equal("raw-store", exported.Manifest.Stores.Single().StoreName);
        Assert.True(exported.Manifest.Stores.Single().RecordCount >= 1);

        await using (var session = await RawStoreScopedSession.OpenAsync(
                         options,
                         RawStoreTenantScope.FromPlatformScope(new PlatformModuleScope("acct_a", "org_a")),
                         CancellationToken.None))
        {
            await RawStoreSqlData.ExecuteAsync(
                session.Connection,
                session.Transaction,
                "DELETE FROM dbo.projects WHERE organization_id = N'org_a';",
                CancellationToken.None);
            await session.CommitAsync(CancellationToken.None);
        }

        var restoreService = new HostedTenantExportService(
            storage,
            [new HostedRawStoreExportProvider(options, storage)],
            CreateExportOptions(),
            time: TimeProvider.System);
        var restored = await restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey),
            CancellationToken.None);
        Assert.True(restored.Restored);
        Assert.True(restored.RecordsRestored >= 1);
        await using (var check = await RawStoreScopedSession.OpenAsync(
                         options,
                         RawStoreTenantScope.FromPlatformScope(new PlatformModuleScope("acct_a", "org_a")),
                         CancellationToken.None))
        {
            Assert.Equal(1, await RawStoreSqlData.ScalarLongAsync(
                check.Connection,
                check.Transaction,
                "SELECT COUNT(*) FROM dbo.projects;",
                null,
                CancellationToken.None));
            await check.CommitAsync(CancellationToken.None);
        }

        await using (var checkB = await RawStoreScopedSession.OpenAsync(
                         options,
                         RawStoreTenantScope.FromPlatformScope(new PlatformModuleScope("acct_a", "org_b")),
                         CancellationToken.None))
        {
            Assert.Equal(1, await RawStoreSqlData.ScalarLongAsync(
                checkB.Connection,
                checkB.Transaction,
                "SELECT COUNT(*) FROM dbo.projects;",
                null,
                CancellationToken.None));
            await checkB.CommitAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Platform_export_runner_marks_platform_export_job_ready()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        using var fixture = new PlatformTestFixture(start: now);
        var (_, _, owner) = await fixture.CreateAccountAsync("acct_a", "acct-a");
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                owner,
                "acct_a",
                "org_a",
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        const string exportId = "exp_platform_runner";
        var created = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(owner, exportId, "acct_a", "org_a"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Queued, created.Status);
        var clock = fixture.Clock;
        var jobs = fixture.Plane.Exports;

        var storage = CreateStorage();
        var provider = new SimpleExportProvider("projects", "1");
        provider.Records.Add(new HostedTenantExportRecord(
            "project",
            "p1",
            """{"organization_id":"org_a","name":"Project"}"""));
        var exports = new HostedTenantExportService(
            storage,
            [provider],
            CreateExportOptions(),
            time: TimeProvider.System);
        var runner = new HostedPlatformDataExportRunner(exports, jobs, clock, TimeSpan.FromMinutes(5));
        var ready = await runner.RunAsync(exportId, now.AddHours(1), CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Ready, ready.Status);
        Assert.StartsWith("tenants/acct_a/org_a/exports/", ready.ObjectKey, StringComparison.Ordinal);
        Assert.True(ready.SizeBytes > 0);
        Assert.Equal(64, ready.Sha256!.Length);
        Assert.NotNull(ready.ExpiresAt);
        Assert.Equal("hosted-export-key:v1", ready.EncryptionKeyRef);
        Assert.NotNull(await storage.GetAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            $"exports/{exportId}{HostedTenantExportFormat.FileExtension}",
            CancellationToken.None));
        var persisted = await jobs.GetAsync(exportId, CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Ready, persisted.Status);
    }

    private HostedObjectStorageAdapter CreateStorage() =>
        new(
            new HostedObjectStorageOptions
            {
                Enabled = true,
                RootDirectory = _root,
                SigningKey = Enumerable.Repeat((byte)17, 32).ToArray(),
                PublicBaseUrl = "https://objects.example.test",
                DefaultQuotaBytes = 16L * 1024 * 1024,
                MaxObjectBytes = 8L * 1024 * 1024,
            },
            TimeProvider.System);

    private HostedTenantExportOptions CreateExportOptions() =>
        new()
        {
            Enabled = true,
            ExportEncryptionKey = _key,
            ExportLifetime = TimeSpan.FromHours(24),
            DownloadUrlLifetime = TimeSpan.FromMinutes(5),
        };

    private static JsonObject ProjectRow(string org, string projectId, string name, string timestamp) =>
        new()
        {
            ["organization_id"] = org,
            ["project_id"] = projectId,
            ["name"] = name,
            ["description"] = null,
            ["status"] = "active",
            ["settings_json"] = "{}",
            ["root_directory"] = "/hosted/" + projectId,
            ["created_at"] = timestamp,
            ["updated_at"] = timestamp,
            ["owner_user_id"] = null,
        };

    private static async Task SetContextAsync(SqlConnection connection, string organizationId) =>
        await CronusFlow.Data.SqlServer.CronusFlowSqlServerTenantContext.SetAsync(
            connection,
            CronusFlow.Data.SqlServer.CronusFlowSqlServerTenantScope.FromVerifiedJob(
                organizationId,
                "provider-test-seed"));

    private static async Task ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarIntAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private sealed class SimpleExportProvider : IHostedTenantExportProvider
    {
        public SimpleExportProvider(string storeName, string schemaVersion)
        {
            StoreName = storeName;
            SchemaVersion = schemaVersion;
        }

        public string StoreName { get; }

        public string SchemaVersion { get; }

        public List<HostedTenantExportRecord> Records { get; } = [];

        public Task<HostedTenantExportStoreSnapshot> ExportAsync(
            string accountId,
            string organizationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HostedTenantExportStoreSnapshot(
                StoreName,
                SchemaVersion,
                Records.ToArray(),
                []));

        public Task<HostedTenantRestoreTargetInspection> InspectRestoreTargetAsync(
            string accountId,
            string organizationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HostedTenantRestoreTargetInspection(true, false));

        public Task<IHostedTenantRestoreStaging> StageRestoreAsync(
            HostedTenantExportStoreSnapshot snapshot,
            string accountId,
            string organizationId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

}
