using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CronusFlow.App;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using Microsoft.Extensions.Configuration;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedRouteIntegrationTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Hosted_identity_options_are_disabled_by_default_and_validate_separate_trust_paths()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        var bound = AppSetup.BindHostedIdentityOptions(configuration);
        Assert.False(bound.Enabled);

        var customer = Provider(
            IdentityPlanes.Customer,
            "https://customer-idp.example",
            "cronusflow-customer",
            "https://app.example/api/auth/hosted/customer/callback");
        var operatorProvider = Provider(
            IdentityPlanes.Operator,
            "https://operator-idp.example",
            "cronusflow-operators",
            "https://app.example/api/auth/hosted/operator/callback");
        new HostedIdentityOptions
        {
            Enabled = true,
            Customer = customer,
            Operator = operatorProvider,
        }.Validate();

        var conflict = new HostedIdentityOptions
        {
            Enabled = true,
            Customer = customer,
            Operator = Provider(
                IdentityPlanes.Operator,
                operatorProvider.Authority,
                operatorProvider.Audience,
                operatorProvider.RedirectUri,
                customer.Issuer),
        };
        var error = Assert.Throws<InvalidOperationException>(() => conflict.Validate());
        Assert.Contains("trust paths", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Hosted_identity_requires_network_mode_before_hosted_storage_is_created()
    {
        using var temp = new TempDirectory();
        var clock = new PlatformTestClock(Start);
        var customerIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer");
        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators");
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.LocalOwner,
            DataDirectory = temp.Path,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            HostedIdentity = HostedOptions(
                temp.Path,
                "https://127.0.0.1:5199",
                customerIdp,
                operatorIdp,
                new CompositeIdpTransport(customerIdp, operatorIdp),
                clock),
        };

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            new WebCommand().StartAsync(options));
        Assert.Contains("Network mode", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(PlatformModuleDatabase.ResolveDatabasePath(
            Path.Combine(temp.Path, "hosted-data"))));
    }

    [Fact]
    public async Task Hosted_routes_keep_the_general_host_rate_limit()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        var clock = new PlatformTestClock(DateTimeOffset.UtcNow);
        var customerIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators")
        {
            Now = clock.UtcNow,
        };
        var port = FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        var hosted = HostedOptions(
            temp.Path,
            baseUrl,
            customerIdp,
            operatorIdp,
            new CompositeIdpTransport(customerIdp, operatorIdp),
            clock);
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = temp.Path,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            RateLimit = new HostRateLimitOptions
            {
                Enabled = true,
                RequestsPerMinute = 2,
                ExpensiveRequestsPerMinute = 60,
                WindowSeconds = 60,
            },
            HostedIdentity = hosted,
        };

        await using var server = await new WebCommand().StartAsync(options);
        var (client, _) = HostedClient(server);
        using var first = await client.GetAsync("/api/auth/hosted/config");
        using var second = await client.GetAsync("/api/auth/hosted/config");
        using var limited = await client.GetAsync("/api/auth/hosted/config");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task Hosted_routes_compose_oidc_cookies_csrf_support_invitations_tenant_and_operator_flows()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        var clock = new PlatformTestClock(DateTimeOffset.UtcNow);
        var customerIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators")
        {
            Now = clock.UtcNow,
        };
        var port = FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = temp.Path,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            HostedIdentity = HostedOptions(
                temp.Path,
                baseUrl,
                customerIdp,
                operatorIdp,
                new CompositeIdpTransport(customerIdp, operatorIdp),
                clock),
        };

        await using var server = await new WebCommand().StartAsync(options);
        var (localClient, localCookies) = HostedClient(server);
        using (var localLogin = await localClient.PostAsJsonAsync(
                   "/api/auth/login",
                   new { name = "owner", password = "correct horse battery" }))
        {
            Assert.Equal(HttpStatusCode.OK, localLogin.StatusCode);
        }

        var localCsrf = localCookies.GetCookies(server.BaseAddress)[SecurityService.CsrfCookie]!.Value;
        string localOrgId;
        using (var organizationResponse = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Demo Organization", description = "Hosted route test" },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, organizationResponse.StatusCode);
            using var doc = JsonDocument.Parse(await organizationResponse.Content.ReadAsStringAsync());
            localOrgId = doc.RootElement.GetProperty("organizationId").GetString()!;
        }

        var hostedData = Path.Combine(temp.Path, "hosted-data");
        var platform = new PlatformControlPlane(
            PlatformModuleDatabase.ResolveDatabasePath(hostedData),
            clock: clock);
        var actor = PlatformActor.Operator("op_owner");
        await platform.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_owner",
                operatorIdp.Issuer,
                "owner-subject",
                "Platform Owner",
                "owner@example.com"),
            CancellationToken.None);
        await platform.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_admin",
                operatorIdp.Issuer,
                "admin-subject",
                "Platform Admin",
                "admin@example.com",
                "op_owner"),
            CancellationToken.None);
        await platform.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                "acc_demo",
                "Demo Account",
                "Demo Account Ltd",
                "demo-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "billing@example.com"),
            CancellationToken.None);
        await platform.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(
                "acc_demo",
                TenantLifecycleActions.ActivateAccount,
                actor),
            CancellationToken.None);
        await platform.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_demo",
                localOrgId,
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var customerUserId = HostedUserIds.Derive(customerIdp.Issuer, "customer-1");
        await platform.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_customer", customerUserId),
            CancellationToken.None);
        await platform.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, "acc_demo", "amem_customer"),
            CancellationToken.None);
        await platform.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(
                actor,
                "acc_demo",
                "amem_customer",
                AccountRoles.AccountOwner),
            CancellationToken.None);

        string localBearer;
        using (var tokenResponse = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   "/api/auth/tokens",
                   new { name = "local-bearer", scopes = new[] { "read" } },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
            using var doc = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
            localBearer = doc.RootElement.GetProperty("token").GetString()!;
        }

        using (var bearerClient = HostedClient(server).Client)
        {
            bearerClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", localBearer);
            using var localMe = await bearerClient.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.OK, localMe.StatusCode);
            using var doc = JsonDocument.Parse(await localMe.Content.ReadAsStringAsync());
            Assert.Equal("local-bearer", doc.RootElement.GetProperty("actor").GetString());
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("hostedIdentity").ValueKind);
        }

        var (anonymous, _) = HostedClient(server);
        using var configResponse = await anonymous.GetAsync("/api/auth/hosted/config");
        Assert.Equal(HttpStatusCode.OK, configResponse.StatusCode);
        using (var configJson = JsonDocument.Parse(
                   await configResponse.Content.ReadAsStringAsync()))
        {
            Assert.True(configJson.RootElement.GetProperty("enabled").GetBoolean());
            Assert.Equal(
                customerIdp.Issuer,
                configJson.RootElement.GetProperty("customer").GetProperty("issuer").GetString());
            Assert.Equal(
                operatorIdp.Issuer,
                configJson.RootElement.GetProperty("operatorPlane").GetProperty("issuer").GetString());
        }

        using (var anonymousMe = await anonymous.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousMe.StatusCode);
            Assert.Equal(
                "hosted_auth_required",
                await ReadCodeAsync(anonymousMe));
        }

        using (var anonymousSupport = await anonymous.PostAsJsonAsync(
                   "/api/auth/hosted/support/sessions/issue",
                   new { grantId = "sup_missing" }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousSupport.StatusCode);
        }

        var (customer, customerCookies) = HostedClient(server);
        await SignInAsync(
            customer,
            "customer",
            customerIdp,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                DisplayName = "Customer Owner",
                Mfa = true,
                AuthTime = clock.UtcNow,
            });
        var customerSessionCookie = customerCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.CustomerSessionCookie];
        var customerCsrfCookie = customerCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.CustomerCsrfCookie];
        Assert.NotNull(customerSessionCookie);
        Assert.NotNull(customerCsrfCookie);
        Assert.True(customerSessionCookie!.HttpOnly);
        Assert.False(customerCsrfCookie!.HttpOnly);
        Assert.True(customerSessionCookie.Secure);
        Assert.Null(customerCookies.GetCookies(server.BaseAddress)[SecurityService.SessionCookie]);

        using (var me = await customer.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            using var doc = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.Equal("customer_user", root.GetProperty("principalType").GetString());
            Assert.Equal("owner@example.com", root.GetProperty("actor").GetString());
            Assert.Equal(
                "acc_demo",
                root.GetProperty("accountMemberships")[0].GetProperty("accountId").GetString());
            Assert.Equal(
                "owner@example.com",
                root.GetProperty("hostedIdentity").GetProperty("email").GetString());
        }

        using (var crossPlane = await customer.GetAsync("/api/auth/me?plane=operator"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, crossPlane.StatusCode);
            Assert.Equal("hosted_session_expired", await ReadCodeAsync(crossPlane));
        }

        using (var addOrganizationRole = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   $"/api/organizations/{localOrgId}/members",
                   new { userId = customerUserId, roles = new[] { RbacRoles.Administrator } },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, addOrganizationRole.StatusCode);
        }

        var csrf = customerCsrfCookie.Value;
        using (var noCsrfInvitation = await customer.PostAsJsonAsync(
                   "/api/auth/hosted/invitations",
                   new
                   {
                       accountId = "acc_demo",
                       organizationId = localOrgId,
                       email = "invited@example.com",
                       role = AccountRoles.AccountMember,
                   }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noCsrfInvitation.StatusCode);
            Assert.Equal("csrf_invalid", await ReadCodeAsync(noCsrfInvitation));
        }

        using (var tenantResponse = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   "/api/auth/hosted/tenant/resolve",
                   new { accountId = "acc_demo", organizationId = localOrgId },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, tenantResponse.StatusCode);
            using var doc = JsonDocument.Parse(await tenantResponse.Content.ReadAsStringAsync());
            Assert.Equal("acc_demo", doc.RootElement.GetProperty("accountId").GetString());
            Assert.Equal(localOrgId, doc.RootElement.GetProperty("organizationId").GetString());
            Assert.Equal(customerUserId, doc.RootElement.GetProperty("principalId").GetString());
        }

        string invitationToken;
        using (var invitationResponse = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   "/api/auth/hosted/invitations",
                   new
                   {
                       accountId = "acc_demo",
                       organizationId = localOrgId,
                       email = "invited@example.com",
                       role = AccountRoles.AccountMember,
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, invitationResponse.StatusCode);
            using var doc = JsonDocument.Parse(await invitationResponse.Content.ReadAsStringAsync());
            invitationToken = doc.RootElement.GetProperty("token").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(invitationToken));
        }

        _ = await platform.Support.RequestAsync(
            new RequestSupportAccessRequest(
                actor,
                "sup_route",
                "acc_demo",
                localOrgId,
                SupportAccessScopes.OrganizationRead,
                "Investigate hosted route integration"),
            CancellationToken.None);
        using (var pendingConsent = await customer.GetAsync(
                   "/api/auth/hosted/support-consent/sup_route"))
        {
            Assert.Equal(HttpStatusCode.OK, pendingConsent.StatusCode);
            using var doc = JsonDocument.Parse(await pendingConsent.Content.ReadAsStringAsync());
            Assert.Equal("pending", doc.RootElement.GetProperty("state").GetString());
            Assert.Equal("Demo Account", doc.RootElement.GetProperty("accountLabel").GetString());
            Assert.Equal("organization_read", doc.RootElement.GetProperty("scope").GetString());
        }

        using (var consentDecision = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   "/api/auth/hosted/support-consent/sup_route/decision",
                   new { approve = true },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, consentDecision.StatusCode);
            using var doc = JsonDocument.Parse(await consentDecision.Content.ReadAsStringAsync());
            Assert.Equal("approved", doc.RootElement.GetProperty("state").GetString());
        }

        var consentedGrant = await platform.Support.GetAsync("sup_route", CancellationToken.None);
        Assert.Equal(customerUserId, consentedGrant.CustomerConsentByUserId);
        Assert.Contains("acc_demo:support_consent:sup_route", consentedGrant.ConsentReference);
        var audit = await platform.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "support_grant.customer_consented"
            && item.TargetId == "sup_route"
            && item.AccountId == "acc_demo"
            && item.OrganizationId == localOrgId
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
        Assert.Contains(audit, item =>
            item.Action == "hosted.customer.signed_in"
            && item.TargetId == customerUserId
            && item.Outcome == PlatformAuditOutcomes.Succeeded);

        _ = await platform.Support.RequestAsync(
            new RequestSupportAccessRequest(
                actor,
                "sup_deny",
                "acc_demo",
                null,
                SupportAccessScopes.AccountMetadata,
                "Denied hosted route request"),
            CancellationToken.None);
        using (var denyDecision = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   "/api/auth/hosted/support-consent/sup_deny/decision",
                   new { approve = false, reason = "Not needed" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, denyDecision.StatusCode);
            using var doc = JsonDocument.Parse(await denyDecision.Content.ReadAsStringAsync());
            Assert.Equal("denied", doc.RootElement.GetProperty("state").GetString());
        }

        string credentialToken;
        string credentialId;
        using (var credentialCreate = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   "/api/auth/hosted/credentials",
                   new
                   {
                       kind = HostedCredentialKinds.ApiToken,
                       accountId = "acc_demo",
                       organizationId = localOrgId,
                       name = "Hosted route credential",
                       scopes = new[] { "read" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, credentialCreate.StatusCode);
            using var doc = JsonDocument.Parse(await credentialCreate.Content.ReadAsStringAsync());
            credentialToken = doc.RootElement.GetProperty("token").GetString()!;
            credentialId = doc.RootElement
                .GetProperty("record")
                .GetProperty("credentialId")
                .GetString()!;
        }

        using (var credentialClient = HostedClient(server).Client)
        {
            credentialClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", credentialToken);
            using (var validate = await credentialClient.PostAsJsonAsync(
                       "/api/auth/hosted/credentials/validate",
                       new
                       {
                           routeKind = HostedRouteKinds.OrganizationData,
                           targetAccountId = "acc_demo",
                           targetOrganizationId = localOrgId,
                           requiredPermission = "project.read",
                       }))
            {
                Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
                using var doc = JsonDocument.Parse(await validate.Content.ReadAsStringAsync());
                Assert.Equal(
                    credentialId,
                    doc.RootElement
                        .GetProperty("credential")
                        .GetProperty("credentialId")
                        .GetString());
            }

            using (var controlPlane = await credentialClient.PostAsJsonAsync(
                       "/api/auth/hosted/credentials/validate",
                       new { routeKind = HostedRouteKinds.PlatformControlPlane }))
            {
                Assert.Equal(HttpStatusCode.Forbidden, controlPlane.StatusCode);
                Assert.Equal(
                    HostedIdentityErrorCodes.ControlPlaneForbidden,
                    await ReadCodeAsync(controlPlane));
            }
        }

        string rotatedToken;
        using (var rotate = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   $"/api/auth/hosted/credentials/{credentialId}/rotate",
                   new { },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
            using var doc = JsonDocument.Parse(await rotate.Content.ReadAsStringAsync());
            rotatedToken = doc.RootElement.GetProperty("token").GetString()!;
            Assert.NotEqual(credentialToken, rotatedToken);
        }

        using (var revokeCredential = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   $"/api/auth/hosted/credentials/{credentialId}/revoke",
                   new { },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, revokeCredential.StatusCode);
            using var doc = JsonDocument.Parse(await revokeCredential.Content.ReadAsStringAsync());
            Assert.Equal(
                HostedCredentialStatuses.Revoked,
                doc.RootElement.GetProperty("status").GetString());
        }

        using (var revokedClient = HostedClient(server).Client)
        {
            revokedClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", rotatedToken);
            using var validate = await revokedClient.PostAsJsonAsync(
                "/api/auth/hosted/credentials/validate",
                new { routeKind = HostedRouteKinds.OrganizationData });
            Assert.Equal(HttpStatusCode.Unauthorized, validate.StatusCode);
            Assert.Equal(HostedIdentityErrorCodes.CredentialRevoked, await ReadCodeAsync(validate));
        }

        var (invitee, inviteeCookies) = HostedClient(server);
        await SignInAsync(
            invitee,
            "customer",
            customerIdp,
            new TestIdpUser
            {
                Subject = "customer-2",
                Email = "invited@example.com",
                DisplayName = "Invited User",
                Mfa = true,
                AuthTime = clock.UtcNow,
            });
        var inviteeCsrf = inviteeCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.CustomerCsrfCookie]!.Value;
        using (var accept = await SendJsonAsync(
                   invitee,
                   HttpMethod.Post,
                   $"/api/auth/hosted/invitations/{Uri.EscapeDataString(invitationToken)}/accept",
                   new { },
                   inviteeCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
            using var doc = JsonDocument.Parse(await accept.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("memberCreated").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("roleCreated").GetBoolean());
        }

        using (var deniedInvitations = await invitee.GetAsync(
                   "/api/auth/hosted/invitations?accountId=acc_demo"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deniedInvitations.StatusCode);
            Assert.Equal("tenant_forbidden", await ReadCodeAsync(deniedInvitations));
        }

        using (var deniedConsent = await invitee.GetAsync(
                   "/api/auth/hosted/support-consent/sup_deny"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deniedConsent.StatusCode);
            Assert.Equal("tenant_forbidden", await ReadCodeAsync(deniedConsent));
        }

        var denialAudit = await platform.Store.ListAuditEventsAsync(2000, CancellationToken.None);
        Assert.Contains(denialAudit, item =>
            item.Action == "hosted.route.denied"
            && item.TargetId == "acc_demo"
            && item.AccountId == "acc_demo"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.TenantForbidden);
        Assert.Contains(denialAudit, item =>
            item.Action == "hosted.support_consent.denied"
            && item.TargetId == "sup_deny"
            && item.AccountId == "acc_demo"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.TenantForbidden);

        _ = await platform.Support.ApproveAsync(
            new SupportAccessActionRequest(
                PlatformActor.Operator("op_admin"),
                "sup_route",
                "Approved for hosted route test"),
            CancellationToken.None);
        _ = await platform.Support.ActivateAsync(
            new ActivateSupportAccessRequest(
                PlatformActor.System("support-runner"),
                "sup_route",
                clock.UtcNow.AddHours(1)),
            CancellationToken.None);

        var (operatorClient, operatorCookies) = HostedClient(server);
        await SignInAsync(
            operatorClient,
            "operator",
            operatorIdp,
            new TestIdpUser
            {
                Subject = "owner-subject",
                Email = "owner@example.com",
                DisplayName = "Platform Owner",
                Mfa = true,
                Roles = [PlatformRoles.PlatformOwner],
                AuthTime = clock.UtcNow,
            });
        var operatorCsrf = operatorCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.OperatorCsrfCookie]!.Value;
        Assert.NotNull(operatorCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.OperatorSessionCookie]);
        using (var operatorMe = await operatorClient.GetAsync("/api/auth/me?plane=operator"))
        {
            Assert.Equal(HttpStatusCode.OK, operatorMe.StatusCode);
            using var doc = JsonDocument.Parse(await operatorMe.Content.ReadAsStringAsync());
            Assert.Equal("operator", doc.RootElement.GetProperty("kind").GetString());
            Assert.Contains(
                PlatformRoles.PlatformOwner,
                doc.RootElement.GetProperty("platformRoles")
                    .EnumerateArray()
                    .Select(item => item.GetString()));
        }

        using (var operatorAsCustomer = await operatorClient.GetAsync("/api/auth/me?plane=customer"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, operatorAsCustomer.StatusCode);
            Assert.Equal("hosted_session_expired", await ReadCodeAsync(operatorAsCustomer));
        }

        using (var missingCsrf = await operatorClient.PostAsJsonAsync(
                   "/api/auth/hosted/support/sessions/issue",
                   new { grantId = "sup_route" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
            Assert.Equal("csrf_invalid", await ReadCodeAsync(missingCsrf));
        }

        string supportSessionId;
        using (var issue = await SendJsonAsync(
                   operatorClient,
                   HttpMethod.Post,
                   "/api/auth/hosted/support/sessions/issue",
                   new { grantId = "sup_route" },
                   operatorCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, issue.StatusCode);
            using var doc = JsonDocument.Parse(await issue.Content.ReadAsStringAsync());
            Assert.StartsWith("cf_sup_", doc.RootElement.GetProperty("token").GetString());
            supportSessionId = doc.RootElement
                .GetProperty("session")
                .GetProperty("supportSessionId")
                .GetString()!;
        }

        using (var revoke = await SendJsonAsync(
                   operatorClient,
                   HttpMethod.Post,
                   "/api/auth/hosted/support/sessions/revoke",
                   new { sessionId = supportSessionId },
                   operatorCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
            using var doc = JsonDocument.Parse(await revoke.Content.ReadAsStringAsync());
            Assert.NotEqual(
                JsonValueKind.Null,
                doc.RootElement.GetProperty("session").GetProperty("revokedAt").ValueKind);
        }

        using (var logoutNoCsrf = await customer.PostAsync(
                   "/api/auth/hosted/customer/logout",
                   new StringContent(string.Empty)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, logoutNoCsrf.StatusCode);
            Assert.Equal("csrf_invalid", await ReadCodeAsync(logoutNoCsrf));
        }

        using (var logout = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   "/api/auth/hosted/customer/logout",
                   new { },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        using (var afterLogout = await customer.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
            var code = await ReadCodeAsync(afterLogout);
            Assert.True(code is "hosted_auth_required" or "hosted_session_expired");
        }

        using (var badCallbackClient = HostedClient(server).Client)
        {
            using var badCallback = await badCallbackClient.GetAsync(
                "/api/auth/hosted/customer/callback?code=bad&state=bad");
            Assert.Equal(HttpStatusCode.Redirect, badCallback.StatusCode);
            Assert.Contains(
                "state=expired",
                badCallback.Headers.Location!.ToString(),
                StringComparison.Ordinal);
            Assert.Contains(
                "code=invalid_state",
                badCallback.Headers.Location!.ToString(),
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Hosted_session_reaches_real_upload_export_object_and_idempotent_routes()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        var clock = new PlatformTestClock(DateTimeOffset.UtcNow);
        var customerIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators")
        {
            Now = clock.UtcNow,
        };
        var port = FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        var key = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
        var objectRoot = Path.Combine(temp.Path, "hosted-objects");
        var hostedEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HostedDataPlaneOptions.SqlServerHostVariable] = "127.0.0.1",
            [HostedDataPlaneOptions.SqlServerDatabaseVariable] = "unused",
            [HostedDataPlaneOptions.SqlServerUsernameVariable] = "unused",
            [HostedDataPlaneOptions.SqlServerPasswordVariable] = "unused",
            [HostedDataPlaneOptions.SqlServerTrustCertificateVariable] = "true",
        };
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = temp.Path,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            HostedIdentity = HostedOptions(
                temp.Path,
                baseUrl,
                customerIdp,
                operatorIdp,
                new CompositeIdpTransport(customerIdp, operatorIdp),
                clock),
            HostedDataPlane = new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = temp.Path,
                Environment = name => hostedEnvironment.TryGetValue(name, out var value) ? value : null,
                ExportProviders = [new EmptyExportProvider()],
                ObjectStorage = new HostedObjectStorageOptions
                {
                    Enabled = true,
                    RootDirectory = objectRoot,
                    SigningKey = key,
                    PublicBaseUrl = baseUrl,
                },
                TenantExport = new HostedTenantExportOptions
                {
                    Enabled = true,
                    ExportEncryptionKey = key,
                    SourceProvider = "test",
                    SourceSchemaVersion = 1,
                },
                TimeProvider = new TestTimeProvider(clock),
            },
        };

        await using var server = await new WebCommand().StartAsync(options);
        var (localClient, localCookies) = HostedClient(server);
        using (var localLogin = await localClient.PostAsJsonAsync(
                   "/api/auth/login",
                   new { name = "owner", password = "correct horse battery" }))
        {
            Assert.Equal(HttpStatusCode.OK, localLogin.StatusCode);
        }

        var localCsrf = localCookies.GetCookies(server.BaseAddress)[SecurityService.CsrfCookie]!.Value;
        string localOrgId;
        using (var organizationResponse = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Hosted Route Organization", description = "Middleware test" },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, organizationResponse.StatusCode);
            using var doc = JsonDocument.Parse(await organizationResponse.Content.ReadAsStringAsync());
            localOrgId = doc.RootElement.GetProperty("organizationId").GetString()!;
        }

        var hostedData = Path.Combine(temp.Path, "hosted-data");
        var platform = new PlatformControlPlane(
            PlatformModuleDatabase.ResolveDatabasePath(hostedData),
            clock: clock);
        var actor = PlatformActor.Operator("op_owner");
        await platform.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_owner",
                operatorIdp.Issuer,
                "owner-subject",
                "Platform Owner",
                "owner@example.com"),
            CancellationToken.None);
        await platform.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                "acc_demo",
                "Demo Account",
                "Demo Account Ltd",
                "demo-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "billing@example.com"),
            CancellationToken.None);
        await platform.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(
                "acc_demo",
                TenantLifecycleActions.ActivateAccount,
                actor),
            CancellationToken.None);
        await platform.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_demo",
                localOrgId,
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var customerUserId = HostedUserIds.Derive(customerIdp.Issuer, "customer-1");
        await platform.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_customer", customerUserId),
            CancellationToken.None);
        await platform.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, "acc_demo", "amem_customer"),
            CancellationToken.None);
        await platform.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(
                actor,
                "acc_demo",
                "amem_customer",
                AccountRoles.AccountOwner),
            CancellationToken.None);
        var (customerClient, customerCookies) = HostedClient(server);
        await SignInAsync(
            customerClient,
            "customer",
            customerIdp,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                DisplayName = "Customer Owner",
                Mfa = true,
                AuthTime = clock.UtcNow,
            });
        using (var addOrganizationRole = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   $"/api/organizations/{localOrgId}/members",
                   new { userId = customerUserId, roles = new[] { RbacRoles.Administrator } },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, addOrganizationRole.StatusCode);
        }

        var csrf = customerCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.CustomerCsrfCookie]!.Value;

        string projectId;
        using (var projectRequest = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
               {
                   Content = JsonContent.Create(new { name = "Hosted project" }),
               })
        {
            projectRequest.Headers.Add("X-CSRF-Token", csrf);
            projectRequest.Headers.Add("Idempotency-Key", "hosted-project-idem-1");
            using var projectResponse = await customerClient.SendAsync(projectRequest);
            Assert.True(
                projectResponse.StatusCode == HttpStatusCode.Created,
                $"project failed: {(int)projectResponse.StatusCode} {await projectResponse.Content.ReadAsStringAsync()}");
            using var doc = JsonDocument.Parse(await projectResponse.Content.ReadAsStringAsync());
            projectId = doc.RootElement.GetProperty("projectId").GetString()!;
        }

        using (var replayRequest = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
               {
                   Content = JsonContent.Create(new { name = "Hosted project" }),
               })
        {
            replayRequest.Headers.Add("X-CSRF-Token", csrf);
            replayRequest.Headers.Add("Idempotency-Key", "hosted-project-idem-1");
            using var replayResponse = await customerClient.SendAsync(replayRequest);
            Assert.Equal(HttpStatusCode.Created, replayResponse.StatusCode);
            Assert.Equal("true", replayResponse.Headers.GetValues("Idempotency-Replayed").Single());
        }

        using (var uploadRequest = new HttpRequestMessage(
                   HttpMethod.Post,
                   $"/api/projects/{projectId}/uploads"))
        {
            var multipart = new MultipartFormDataContent();
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes("hosted upload body"));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            multipart.Add(file, "file", "note.txt");
            uploadRequest.Content = multipart;
            uploadRequest.Headers.Add("X-CSRF-Token", csrf);
            using var uploadResponse = await customerClient.SendAsync(uploadRequest);
            Assert.Equal(HttpStatusCode.Created, uploadResponse.StatusCode);
        }

        Assert.Contains(
            Directory.GetFiles(objectRoot, "*", SearchOption.AllDirectories),
            path => path.Replace('\\', '/').Contains(
                $"/tenants/acc_demo/{localOrgId}/uploads/",
                StringComparison.Ordinal));

        string exportId;
        string exportSignedUrl;
        string exportRelativeKey;
        using (var exportRequest = new HttpRequestMessage(
                   HttpMethod.Post,
                   "/api/internal/hosted/exports")
               {
                   Content = JsonContent.Create(new { }),
               })
        {
            exportRequest.Headers.Add("X-CSRF-Token", csrf);
            using var exportResponse = await customerClient.SendAsync(exportRequest);
            Assert.Equal(HttpStatusCode.Created, exportResponse.StatusCode);
            using var doc = JsonDocument.Parse(await exportResponse.Content.ReadAsStringAsync());
            Assert.Equal("acc_demo", doc.RootElement.GetProperty("accountId").GetString());
            Assert.Equal(localOrgId, doc.RootElement.GetProperty("organizationId").GetString());
            exportId = doc.RootElement.GetProperty("exportId").GetString()!;
            exportSignedUrl = doc.RootElement.GetProperty("signedUrl").GetString()!;
            exportRelativeKey = doc.RootElement.GetProperty("relativeObjectKey").GetString()!;
        }

        using (var objectResponse = await customerClient.GetAsync(exportSignedUrl))
        {
            Assert.Equal(HttpStatusCode.OK, objectResponse.StatusCode);
            Assert.True((await objectResponse.Content.ReadAsByteArrayAsync()).Length > 0);
        }

        using (var statusResponse = await customerClient.GetAsync(
                   $"/api/internal/hosted/exports/{exportId}"))
        {
            Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
            using var doc = JsonDocument.Parse(await statusResponse.Content.ReadAsStringAsync());
            Assert.Equal("ready", doc.RootElement.GetProperty("state").GetString());
        }

        using (var downloadRequest = new HttpRequestMessage(
                   HttpMethod.Get,
                   $"/api/internal/hosted/exports/{exportId}/download-url"))
        {
            using var downloadResponse = await customerClient.SendAsync(downloadRequest);
            Assert.Equal(HttpStatusCode.OK, downloadResponse.StatusCode);
            using var doc = JsonDocument.Parse(await downloadResponse.Content.ReadAsStringAsync());
            var downloadUrl = doc.RootElement.GetProperty("url").GetString()!;
            using var objectResponse = await customerClient.GetAsync(downloadUrl);
            Assert.Equal(HttpStatusCode.OK, objectResponse.StatusCode);
            Assert.True((await objectResponse.Content.ReadAsByteArrayAsync()).Length > 0);
        }

        using (var restoreRequest = new HttpRequestMessage(
                   HttpMethod.Post,
                   "/api/internal/hosted/exports/restore")
               {
                   Content = JsonContent.Create(new
                   {
                       relativeObjectKey = exportRelativeKey,
                       idempotencyKey = "hosted-restore-1",
                   }),
               })
        {
            restoreRequest.Headers.Add("X-CSRF-Token", csrf);
            using var restoreResponse = await customerClient.SendAsync(restoreRequest);
            Assert.Equal(HttpStatusCode.OK, restoreResponse.StatusCode);
            using var doc = JsonDocument.Parse(await restoreResponse.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("restored").GetBoolean());
            Assert.Equal("acc_demo", doc.RootElement.GetProperty("accountId").GetString());
            Assert.Equal(localOrgId, doc.RootElement.GetProperty("organizationId").GetString());
        }

        using (var cancelRequest = new HttpRequestMessage(
                   HttpMethod.Post,
                   $"/api/internal/hosted/exports/{exportId}/cancel"))
        {
            cancelRequest.Headers.Add("X-CSRF-Token", csrf);
            using var cancelResponse = await customerClient.SendAsync(cancelRequest);
            Assert.Equal(HttpStatusCode.NoContent, cancelResponse.StatusCode);
        }

        using (var secretResponse = await customerClient.GetAsync(
                   $"/api/organizations/{localOrgId}/databases/connections/conn_missing/secret"))
        {
            Assert.Equal(HttpStatusCode.NotFound, secretResponse.StatusCode);
        }
    }

    [Fact]
    public async Task Hosted_session_route_uses_general_host_rate_limit()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        var clock = new PlatformTestClock(DateTimeOffset.UtcNow);
        var customerIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators")
        {
            Now = clock.UtcNow,
        };
        var port = FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = temp.Path,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            RateLimit = new HostRateLimitOptions
            {
                Enabled = true,
                RequestsPerMinute = 2,
                ExpensiveRequestsPerMinute = 60,
                WindowSeconds = 60,
            },
            HostedIdentity = HostedOptions(
                temp.Path,
                baseUrl,
                customerIdp,
                operatorIdp,
                new CompositeIdpTransport(customerIdp, operatorIdp),
                clock),
            HostedDataPlane = new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = temp.Path,
                Environment = _ => null,
            },
        };

        await using var server = await new WebCommand().StartAsync(options);
        var (localClient, localCookies) = HostedClient(server);
        using (var localLogin = await localClient.PostAsJsonAsync(
                   "/api/auth/login",
                   new { name = "owner", password = "correct horse battery" }))
        {
            Assert.Equal(HttpStatusCode.OK, localLogin.StatusCode);
        }

        var localCsrf = localCookies.GetCookies(server.BaseAddress)[SecurityService.CsrfCookie]!.Value;
        string localOrgId;
        using (var organizationResponse = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Rate Limit Organization", description = "Middleware rate-limit test" },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, organizationResponse.StatusCode);
            using var doc = JsonDocument.Parse(await organizationResponse.Content.ReadAsStringAsync());
            localOrgId = doc.RootElement.GetProperty("organizationId").GetString()!;
        }

        var hostedData = Path.Combine(temp.Path, "hosted-data");
        var platform = new PlatformControlPlane(
            PlatformModuleDatabase.ResolveDatabasePath(hostedData),
            clock: clock);
        var actor = PlatformActor.Operator("op_owner");
        await platform.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_owner",
                operatorIdp.Issuer,
                "owner-subject",
                "Platform Owner",
                "owner@example.com"),
            CancellationToken.None);
        await platform.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                "acc_demo",
                "Demo Account",
                "Demo Account Ltd",
                "demo-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "billing@example.com"),
            CancellationToken.None);
        await platform.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(
                "acc_demo",
                TenantLifecycleActions.ActivateAccount,
                actor),
            CancellationToken.None);
        await platform.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_demo",
                localOrgId,
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var customerUserId = HostedUserIds.Derive(customerIdp.Issuer, "customer-1");
        await platform.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_customer", customerUserId),
            CancellationToken.None);
        await platform.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, "acc_demo", "amem_customer"),
            CancellationToken.None);
        await platform.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(
                actor,
                "acc_demo",
                "amem_customer",
                AccountRoles.AccountOwner),
            CancellationToken.None);

        var (customerClient, customerCookies) = HostedClient(server);
        await SignInAsync(
            customerClient,
            "customer",
            customerIdp,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                DisplayName = "Customer Owner",
                Mfa = true,
                AuthTime = clock.UtcNow,
            });
        using (var addOrganizationRole = await SendJsonAsync(
                   localClient,
                   HttpMethod.Post,
                   $"/api/organizations/{localOrgId}/members",
                   new { userId = customerUserId, roles = new[] { RbacRoles.Administrator } },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, addOrganizationRole.StatusCode);
        }

        using (var first = await customerClient.GetAsync("/api/projects"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var second = await customerClient.GetAsync("/api/projects"))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        }

        using (var limited = await customerClient.GetAsync("/api/projects"))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        }
    }

    private static HostedIdentityOptions HostedOptions(
        string dataDirectory,
        string baseUrl,
        HostedInMemoryTestIdP customerIdp,
        HostedInMemoryTestIdP operatorIdp,
        IOidcHttpTransport transport,
        IPlatformClock clock,
        IHostedOrganizationRoleResolver? organizationRoles = null) => new()
    {
        Enabled = true,
        DataDirectory = "hosted-data",
        SessionDatabasePath = "hosted-sessions.db",
        Customer = Provider(
            IdentityPlanes.Customer,
            customerIdp.Issuer,
            customerIdp.Audience,
            $"{baseUrl}/api/auth/hosted/customer/callback",
            customerIdp.Authority),
        Operator = Provider(
            IdentityPlanes.Operator,
            operatorIdp.Issuer,
            operatorIdp.Audience,
            $"{baseUrl}/api/auth/hosted/operator/callback",
            operatorIdp.Authority),
        Protection = new HostedAuthProtectionOptions
        {
            MaxRequestsPerWindow = 200,
            MaxFailedAttempts = 20,
        },
        OidcTransport = transport,
        Clock = clock,
        OrganizationRoleResolver = organizationRoles,
    };

    private static HostedOidcProviderOptions Provider(
        string plane,
        string authority,
        string audience,
        string redirectUri,
        string? issuer = null) => new()
    {
        Plane = plane,
        Authority = authority,
        Issuer = issuer ?? authority,
        ClientId = $"cronusflow-{plane}",
        Audience = audience,
        RedirectUri = redirectUri,
        AllowedCallbackOrigins = [new Uri(redirectUri).GetLeftPart(UriPartial.Authority)],
        Scopes = ["openid", "profile", "email"],
    };

    private static async Task SignInAsync(
        HttpClient client,
        string plane,
        HostedInMemoryTestIdP idp,
        TestIdpUser user)
    {
        using var login = await client.GetAsync($"/api/auth/hosted/{plane}/login");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var authorizeUrl = login.Headers.Location!.ToString();
        Assert.True(
            authorizeUrl.StartsWith("https://", StringComparison.Ordinal),
            $"Expected an identity provider redirect, got: {authorizeUrl}");
        var query = ParseQuery(authorizeUrl);
        idp.Now = user.AuthTime ?? idp.Now;
        var code = idp.AuthorizeCode(query["nonce"], query["code_challenge"], user);
        using var callback = await client.GetAsync(
            $"/api/auth/hosted/{plane}/callback?code={Uri.EscapeDataString(code)}"
            + $"&state={Uri.EscapeDataString(query["state"])}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Contains(
            "state=consent",
            callback.Headers.Location!.ToString(),
            StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object body,
        string? csrf)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body),
        };
        if (!string.IsNullOrWhiteSpace(csrf))
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        return await client.SendAsync(request);
    }

    private static async Task<string?> ReadCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;
    }

    private static Dictionary<string, string> ParseQuery(string url)
    {
        var question = url.IndexOf('?');
        var query = question < 0 ? string.Empty : url[(question + 1)..];
        var hash = query.IndexOf('#');
        if (hash >= 0)
        {
            query = query[..hash];
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=');
            var key = index < 0 ? part : part[..index];
            var value = index < 0 ? string.Empty : part[(index + 1)..];
            values[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
        }

        return values;
    }

    private static (HttpClient Client, CookieContainer Cookies) HostedClient(WebServerHandle server)
    {
        var cookies = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookies,
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return (new HttpClient(handler) { BaseAddress = server.BaseAddress }, cookies);
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class EmptyExportProvider : IHostedTenantExportProvider
    {
        public string StoreName => "empty";

        public string SchemaVersion => "1";

        public Task<HostedTenantExportStoreSnapshot> ExportAsync(
            string accountId,
            string organizationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HostedTenantExportStoreSnapshot(StoreName, SchemaVersion, [], []));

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
            Task.FromResult<IHostedTenantRestoreStaging>(new NoopStaging());

        private sealed class NoopStaging : IHostedTenantRestoreStaging
        {
            public Task CommitAsync(CancellationToken cancellationToken) =>
                Task.CompletedTask;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class TestTimeProvider(PlatformTestClock clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.UtcNow;
    }

    private sealed class CompositeIdpTransport : IOidcHttpTransport
    {
        private readonly HostedInMemoryTestIdP[] _idps;

        public CompositeIdpTransport(params HostedInMemoryTestIdP[] idps)
        {
            _idps = idps;
        }

        public Task<OidcHttpResponse> SendAsync(
            HttpMethod method,
            Uri uri,
            string? body = null,
            string? contentType = null,
            CancellationToken cancellationToken = default)
        {
            var target = uri.AbsoluteUri;
            var idp = _idps.FirstOrDefault(item =>
                target.StartsWith(
                    item.Authority.TrimEnd('/') + "/",
                    StringComparison.OrdinalIgnoreCase))
                ?? throw new HttpRequestException($"No test identity provider for {target}.");
            return idp.SendAsync(method, uri, body, contentType, cancellationToken);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-hosted-routes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
