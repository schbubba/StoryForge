using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Databases;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.Webhooks;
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
}
