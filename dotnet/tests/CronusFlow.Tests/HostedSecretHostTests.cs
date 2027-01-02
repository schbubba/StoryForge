using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Databases;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.Webhooks;
using System.Net;
using System.Text;
using CronusFlow.App.Web.Settings;
using CronusFlow.HostedData;
using CronusFlow.Identity;
using CronusFlow.Webhooks;
using Xunit;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedSecretHostTests
{
    private static TenantContext Tenant(string organizationId, string suffix) =>
        new()
        {
            OrganizationId = organizationId,
            AccountId = "acct_" + suffix,
            PrincipalId = "user_" + suffix,
            PrincipalType = "customer_user",
            RequestId = "req_" + suffix,
        };

    [Fact]
    public void Self_hosted_composition_keeps_existing_vaults_without_a_hosted_manager()
    {
        Assert.Null(HostedSecretVaults.TryCreate(null));
    }

    [Phase3SqlServerFact]
    public async Task Hosted_vault_adapters_round_trip_rotate_revoke_and_keep_values_out_of_status()
    {
        await using var scope = await HostedSecretSqlTestScope.CreateAsync();
        var vaults = HostedSecretVaults.TryCreate(scope.CreateManager());
        Assert.NotNull(vaults);

        using (TenantContextScope.Begin(Tenant("org_host_a", "a")))
        {
            var emailStatus = await vaults.Email.SetAsync(
                "org_host_a", "conn_1", "email-secret-value", CancellationToken.None);
            Assert.True(emailStatus.SecretSet);
            Assert.Null(emailStatus.Warning);
            Assert.DoesNotContain("email-secret-value", emailStatus.ToString(), StringComparison.Ordinal);
            Assert.Equal(
                "email-secret-value",
                await vaults.Email.ResolveAsync("org_host_a", "conn_1", CancellationToken.None));

            var databaseStatus = await vaults.Database.SetAsync(
                "org_host_a", "db_1", "database-secret-value", CancellationToken.None);
            Assert.True(databaseStatus.SecretSet);
            Assert.Equal(
                "database-secret-value",
                await vaults.Database.ResolveAsync("org_host_a", "db_1", CancellationToken.None));

            var webhookStatus = await vaults.Webhook.SetAsync(
                WebhookSecretReferences.SubscriptionsKind,
                "org_host_a",
                "sub_1",
                "webhook-secret-value",
                CancellationToken.None);
            Assert.True(webhookStatus.SecretSet);
            Assert.Equal(
                "webhook-secret-value",
                await vaults.Webhook.ResolveAsync(
                    WebhookSecretReferences.SubscriptionsKind,
                    "org_host_a",
                    "sub_1",
                    CancellationToken.None));

            var calendarReference = await vaults.Calendar.StoreAsync(
                "org_host_a", "cal_1", "calendar-secret-value", CancellationToken.None);
            Assert.StartsWith("vault://hosted/org_host_a/calendar/cal_1", calendarReference, StringComparison.Ordinal);
            Assert.Equal(
                "calendar-secret-value",
                await vaults.Calendar.ResolveAsync(calendarReference, CancellationToken.None));

            var integrationReference = await vaults.IntegrationVault.SetAsync(
                "org_host_a", "int_1", "integration-secret-value", CancellationToken.None);
            Assert.Equal(
                "vault://integrations/org_host_a/int_1",
                integrationReference);
            Assert.Equal(
                "integration-secret-value",
                await vaults.IntegrationResolver.ResolveSecretAsync(
                    "org_host_a", "int_1", integrationReference));
            Assert.Null(await vaults.IntegrationResolver.ResolveSecretAsync(
                "org_host_a", "int_other", integrationReference));

            var firstProvider = await vaults.ProviderCredentials.SetAsync(
                "org_host_a", "openai", "provider-secret-1", CancellationToken.None);
            Assert.True(firstProvider.SecretSet);
            Assert.Equal(1, firstProvider.Version);
            Assert.DoesNotContain("provider-secret-1", firstProvider.ToString(), StringComparison.Ordinal);

            var rotatedProvider = await vaults.ProviderCredentials.SetAsync(
                "org_host_a", "openai", "provider-secret-2", CancellationToken.None);
            Assert.Equal(2, rotatedProvider.Version);
            Assert.Equal(
                "provider-secret-2",
                await vaults.ProviderCredentials.ResolveAsync(
                    "org_host_a", "openai", CancellationToken.None));

            var removed = await vaults.Email.RemoveAsync(
                "org_host_a", "conn_1", CancellationToken.None);
            Assert.True(removed.Removed);
            Assert.False(removed.SecretSet);
            Assert.Null(await vaults.Email.ResolveAsync(
                "org_host_a", "conn_1", CancellationToken.None));

            Assert.True(await vaults.Calendar.RemoveAsync(
                calendarReference, CancellationToken.None));
            await Assert.ThrowsAsync<CalendarVaultException>(() =>
                vaults.Calendar.ResolveAsync(calendarReference, CancellationToken.None));
        }

        using (TenantContextScope.Begin(Tenant("org_host_b", "b")))
        {
            await Assert.ThrowsAsync<EmailVaultException>(() =>
                vaults.Email.GetStatusAsync("org_host_a", "conn_2", CancellationToken.None));
            await Assert.ThrowsAsync<DatabaseVaultException>(() =>
                vaults.Database.ResolveAsync("org_host_a", "db_1", CancellationToken.None));
            await Assert.ThrowsAsync<WebhooksVaultException>(() =>
                vaults.Webhook.GetStatusAsync(
                    WebhookSecretReferences.SubscriptionsKind,
                    "org_host_a",
                    "sub_1",
                    CancellationToken.None));

            Assert.Null(await vaults.Database.ResolveAsync(
                "org_host_b", "db_1", CancellationToken.None));
            Assert.Null(await vaults.ProviderCredentials.ResolveAsync(
                "org_host_b", "openai", CancellationToken.None));
            Assert.Null(await vaults.IntegrationResolver.ResolveSecretAsync(
                "org_host_b",
                "int_1",
                "vault://integrations/org_host_a/int_1"));

            var separate = await vaults.Database.SetAsync(
                "org_host_b", "db_1", "tenant-b-secret", CancellationToken.None);
            Assert.True(separate.SecretSet);
            Assert.Equal(
                "tenant-b-secret",
                await vaults.Database.ResolveAsync("org_host_b", "db_1", CancellationToken.None));
        }

        using (TenantContextScope.Begin(Tenant("org_host_a", "a")))
        {
            Assert.Equal(
                "database-secret-value",
                await vaults.Database.ResolveAsync("org_host_a", "db_1", CancellationToken.None));
        }

        await Assert.ThrowsAsync<EmailVaultException>(() =>
            vaults.Email.ResolveAsync("org_host_a", "conn_1", CancellationToken.None));
    }

    [Phase3SqlServerFact]
    public async Task Hosted_provider_settings_use_tenant_secret_namespaces_not_the_runtime_route()
    {
        await using var scope = await HostedSecretSqlTestScope.CreateAsync();
        var manager = scope.CreateManager();
        var vaults = HostedSecretVaults.TryCreate(manager);
        Assert.NotNull(vaults);
        using var runtime = new RecordingRuntimeHandler();
        using var http = new HttpClient(runtime);
        using var transport = new ProviderSettingsTransport(
            new Uri("http://runtime.test"),
            httpClient: http);
        using var service = new ProviderSettingsService(
            transport,
            vaults!.ProviderCredentials,
            hostedMode: true);

        using (TenantContextScope.Begin(Tenant("org_host_a", "a")))
        {
            var set = await service.UpdateCredentialAsync(
                "openai",
                "provider-secret-1",
                CancellationToken.None);
            Assert.True(set.ApiKeySet);
            Assert.Equal("managed", set.ApiKeySource);
            Assert.DoesNotContain("provider-secret-1", set.ToString(), StringComparison.Ordinal);

            var listed = await service.ListAsync(CancellationToken.None);
            var openai = listed.Single(provider => provider.ProviderId == "openai");
            Assert.True(openai.ApiKeySet);
            Assert.Equal("managed", openai.ApiKeySource);
            Assert.DoesNotContain("provider-secret-1", openai.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(
                runtime.Paths,
                path => path.Contains("/credential", StringComparison.Ordinal));

            var rotated = await service.UpdateCredentialAsync(
                "openai",
                "provider-secret-2",
                CancellationToken.None);
            Assert.True(rotated.ApiKeySet);
            Assert.Equal("managed", rotated.ApiKeySource);
            Assert.Equal(
                "provider-secret-2",
                await vaults.ProviderCredentials.ResolveAsync(
                    "org_host_a", "openai", CancellationToken.None));
            Assert.Equal(
                2,
                (await vaults.ProviderCredentials.GetStatusAsync(
                    "org_host_a", "openai", CancellationToken.None)).Version);

            var revoked = await service.UpdateCredentialAsync(
                "openai",
                null,
                CancellationToken.None);
            Assert.False(revoked.ApiKeySet);
            Assert.Equal("unset", revoked.ApiKeySource);
            Assert.Null(await vaults.ProviderCredentials.ResolveAsync(
                "org_host_a", "openai", CancellationToken.None));

            var reactivated = await service.UpdateCredentialAsync(
                "openai",
                "provider-secret-3",
                CancellationToken.None);
            Assert.True(reactivated.ApiKeySet);
            Assert.Equal("managed", reactivated.ApiKeySource);
            var reactivatedStatus = await vaults.ProviderCredentials.GetStatusAsync(
                "org_host_a", "openai", CancellationToken.None);
            Assert.True(reactivatedStatus.SecretSet);
            Assert.False(reactivatedStatus.Revoked);
            Assert.Equal(3, reactivatedStatus.Version);
            Assert.Equal(
                "provider-secret-3",
                await vaults.ProviderCredentials.ResolveAsync(
                    "org_host_a", "openai", CancellationToken.None));
        }

        using (TenantContextScope.Begin(Tenant("org_host_b", "b")))
        {
            var listed = await service.ListAsync(CancellationToken.None);
            var openai = listed.Single(provider => provider.ProviderId == "openai");
            Assert.False(openai.ApiKeySet);
            Assert.Equal("unset", openai.ApiKeySource);
            var mismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
                vaults.ProviderCredentials.GetStatusAsync(
                    "org_host_a", "openai", CancellationToken.None));
            Assert.Equal("tenant_scope_mismatch", mismatch.Code);
        }

        var missing = await Assert.ThrowsAsync<ProviderSettingsException>(() =>
            service.UpdateCredentialAsync("openai", null, CancellationToken.None));
        Assert.Equal(403, missing.StatusCode);
        var missingList = await Assert.ThrowsAsync<ProviderSettingsException>(() =>
            service.ListAsync(CancellationToken.None));
        Assert.Equal(403, missingList.StatusCode);

        var audit = await manager.ListAuditAsync("org_host_a", null, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == CronusFlow.HostedData.Secrets.HostedSecretAuditActions.Put
            && item.Outcome == CronusFlow.HostedData.Secrets.HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == CronusFlow.HostedData.Secrets.HostedSecretAuditActions.Rotate
            && item.Outcome == CronusFlow.HostedData.Secrets.HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == CronusFlow.HostedData.Secrets.HostedSecretAuditActions.Revoke
            && item.Outcome == CronusFlow.HostedData.Secrets.HostedSecretAuditOutcomes.Succeeded);
        Assert.Contains(audit, item => item.Action == CronusFlow.HostedData.Secrets.HostedSecretAuditActions.Reactivate
            && item.Outcome == CronusFlow.HostedData.Secrets.HostedSecretAuditOutcomes.Succeeded);
        Assert.DoesNotContain("provider-secret", audit.ToString(), StringComparison.Ordinal);
    }

    private sealed class RecordingRuntimeHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            if (path == "/v1/admin/integrations/openai/credential")
            {
                throw new InvalidOperationException(
                    "Hosted provider credentials must not use the runtime global credential route.");
            }

            var json = path switch
            {
                "/v1/admin/config" => """
                    {
                      "config": {"providers": {"openai": true}, "integration_endpoints": {}},
                      "integrations": [
                        {
                          "definition_id": "openai",
                          "enabled": true,
                          "verified": true,
                          "api_key_set": true,
                          "api_key_source": "environment",
                          "restart_required": true,
                          "warning": null,
                          "base_url": "https://api.openai.test"
                        }
                      ]
                    }
                    """,
                "/v1/capabilities" => """{"providers":[{"provider_id":"openai","model_count":2}]}""",
                _ => throw new InvalidOperationException($"Unexpected runtime path '{path}'."),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
