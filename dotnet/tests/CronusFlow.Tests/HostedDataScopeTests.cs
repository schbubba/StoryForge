using CronusFlow.Data;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Secrets;
using CronusFlow.Identity;
using CronusFlow.RawStore.SqlServer;
using Xunit;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedDataScopeTests
{
    private static TenantContext Context(string organizationId = "org_a", string principalId = "user_1") =>
        new()
        {
            OrganizationId = organizationId,
            AccountId = "acct_1",
            PrincipalId = principalId,
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            RequestId = "req_1",
            JobId = "job_1",
        };

    [Fact]
    public void Tenant_context_creates_explicit_server_scope()
    {
        var scope = HostedScope.FromTenantContext(Context());

        Assert.True(scope.IsTenant);
        Assert.Equal("org_a", scope.OrganizationId);
        Assert.Equal("hosted-route", scope.ServerSource);
        Assert.Equal("user_1", scope.ActorId);
        Assert.Equal("job_1", scope.JobId);
        Assert.Equal("req_1", scope.RequestId);
        Assert.Throws<HostedScopeException>(() =>
            HostedScopeGuard.RequireOrganization(null, "org_a"));
    }

    [Fact]
    public void Scope_rejects_client_supplied_organization_and_wrong_tenant()
    {
        var scope = HostedScope.CreateTenant("org_a", "hosted-route", "user_1");

        var client = Assert.Throws<HostedScopeException>(() =>
            HostedScopeGuard.RequireOrganization(scope, "org_a", clientSuppliedOrganizationId: "org_a"));
        Assert.Equal("client_scope_rejected", client.Code);

        var mismatch = Assert.Throws<HostedScopeException>(() =>
            HostedScopeGuard.RequireOrganization(scope, "org_b"));
        Assert.Equal("tenant_scope_mismatch", mismatch.Code);

        var accepted = HostedScopeGuard.RequireOrganization(scope, "org_a");
        Assert.Equal(scope, accepted);
    }

    [Fact]
    public void Trusted_scope_is_server_owned_and_allowlisted()
    {
        var trusted = HostedScope.CreateTrusted("restore", "restore", "org_a");
        Assert.True(trusted.IsTrusted);
        Assert.Equal("restore", trusted.TrustedPurpose);
        Assert.Equal(trusted, HostedScopeGuard.RequireTrusted(trusted, "restore"));
        Assert.Throws<HostedScopeException>(() =>
            HostedScopeGuard.RequireTrusted(trusted, "deletion"));
        Assert.Throws<HostedScopeException>(() =>
            HostedScope.CreateTrusted("anything", "restore"));
        Assert.Throws<HostedScopeException>(() =>
            HostedScope.CreateTrusted("restore", "client"));
        Assert.Throws<HostedScopeException>(() =>
            HostedScopeGuard.RequireTenant(trusted));
    }

    [Fact]
    public void Data_scope_mismatch_fails_closed()
    {
        var mismatched = Assert.Throws<HostedScopeException>(() =>
            HostedScopeGuard.RequireDataScope(DataScope.ForOrganization("org_b"), "org_a"));
        Assert.Equal("data_scope_rejected", mismatched.Code);

        HostedScopeGuard.RequireDataScope(DataScope.ForOrganization("org_a"), "org_a");
    }

    [Fact]
    public void Raw_store_scope_rejects_missing_and_client_supplied_scope()
    {
        var missing = Assert.Throws<RawStoreScopeException>(() =>
            RawStoreTenantScope.RequireVerified(null, null));
        Assert.Equal("tenant_scope_missing", missing.Code);

        var verified = RawStoreTenantScope.FromPlatformScope(
            new CronusFlow.Platform.PlatformModuleScope("acct_1", "org_a"));
        var client = Assert.Throws<RawStoreScopeException>(() =>
            RawStoreTenantScope.RequireVerified(verified, "org_a"));
        Assert.Equal("client_scope_rejected", client.Code);
    }

    [Fact]
    public void Guard_flags_unscoped_hosted_writer_but_accepts_marked_scope()
    {
        var unscoped = HostedRepositoryScopeGuard.ValidateType(typeof(UnscopedTestWriter), requireHostedNamespace: false);
        Assert.NotEmpty(unscoped);
        Assert.Contains(unscoped, item => item.Contains("UnscopedTestWriter", StringComparison.Ordinal));

        var scoped = HostedRepositoryScopeGuard.ValidateType(typeof(ScopedTestWriter), requireHostedNamespace: false);
        Assert.Empty(scoped);
    }

    [Fact]
    public void Existing_hosted_repositories_and_writers_pass_the_scope_guard()
    {
        var assemblies = new[]
        {
            typeof(TenantAwareSecretManager).Assembly,
            typeof(RawStoreTenantScope).Assembly,
            typeof(CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase).Assembly,
            typeof(CronusFlow.Webhooks.Data.SqlServer.WebhooksSqlServerModuleDatabase).Assembly,
            typeof(CronusFlow.Reporting.Data.ReportingModuleDatabase).Assembly,
            typeof(CronusFlow.Webhooks.Data.WebhooksModuleDatabase).Assembly,
            typeof(CronusFlow.Databases.Data.DatabasesModuleDatabase).Assembly,
            typeof(CronusFlow.Platform.Data.PlatformHostedStartup).Assembly,
            typeof(CronusFlow.App.Web.HostRateLimitOptions).Assembly,
        };
        var violations = HostedRepositoryScopeGuard.FindUnscopedTypes(assemblies);
        Assert.Empty(violations);
    }

    [Fact]
    public void Guard_scans_module_data_and_hosted_app_assemblies_too()
    {
        var assemblies = new[]
        {
            typeof(CronusFlow.Reporting.Data.SqlServer.ReportingSqlServerModuleDatabase).Assembly,
            typeof(CronusFlow.Reporting.Data.ReportingModuleDatabase).Assembly,
            typeof(CronusFlow.App.Web.HostRateLimitOptions).Assembly,
        };
        var violations = HostedRepositoryScopeGuard.FindUnscopedTypes(assemblies);
        Assert.Empty(violations);
    }

    [Fact]
    public void Hosted_data_plane_flags_default_off_and_enable_explicitly()
    {
        foreach (var area in HostedDataPlaneFlags.All)
        {
            Assert.False(HostedDataPlaneFlags.IsEnabled(area));
            var variable = HostedDataPlaneFlags.VariableName(area);
            Assert.StartsWith("CRONUSFLOW_HOSTED_", variable, StringComparison.Ordinal);
            Assert.True(HostedDataPlaneFlags.IsEnabled(
                area,
                name => name == variable ? "true" : null));
        }

        Assert.False(HostedDataPlaneFlags.IsEnabled("object-storage", _ => "yes"));
        Assert.False(HostedDataPlaneFlags.IsEnabled("unknown", _ => "true"));
        Assert.Throws<HostedScopeException>(() => HostedDataPlaneFlags.EnsureEnabled("object-storage"));
    }

    [Fact]
    public void Enablement_matrix_lists_module_and_data_plane_flags()
    {
        var rows = HostedDataPlaneFlags.BuildEnablementMatrix(_ => null);
        Assert.All(rows, row => Assert.False(row.EnabledByDefault));
        Assert.Contains(rows, row => row.Name == "data-plane:object-storage");
        Assert.Contains(rows, row => row.Name.StartsWith("module:", StringComparison.Ordinal));
        Assert.All(rows, row => Assert.False(string.IsNullOrWhiteSpace(row.ScopeRequirement)));
    }
}

public sealed class UnscopedTestWriter
{
    public void Write(string value) => _ = value;
}

[HostedScopeRequired(HostedScopeKind.Tenant)]
public sealed class ScopedTestWriter
{
    public void Write(string organizationId, string value) => _ = value;
}
