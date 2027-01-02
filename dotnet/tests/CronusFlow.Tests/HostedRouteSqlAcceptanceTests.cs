using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CronusFlow.App;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Databases;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.Data.SqlServer;
using CronusFlow.Databases;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Secrets;
using CronusFlow.HostedData.State;
using CronusFlow.Identity;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using Microsoft.Data.SqlClient;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedRouteSqlAcceptanceTests
{
    private static readonly byte[] TestKey =
        Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

    [Phase3SqlServerFact]
    public async Task Hosted_secret_route_uses_sql_secret_manager_for_set_status_rotate_and_revoke()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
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
        var environment = SqlEnvironment(scope);
        environment[HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.SecretManager)] = "true";
        var options = BuildOptions(
            temp.Path,
            port,
            baseUrl,
            HostedIdentityOptions(customerIdp, operatorIdp, clock, baseUrl),
            new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = temp.Path,
                Environment = name => environment.TryGetValue(name, out var value) ? value : null,
                SecretManager = new HostedSecretManagerOptions(
                    "k1",
                    new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["k1"] = TestKey }),
                TimeProvider = new TestTimeProvider(clock),
            },
            databasePolicy: DatabasePolicy());

        await using var server = await new WebCommand().StartAsync(options);
        var setup = await SetUpAccountAsync(
            server,
            temp.Path,
            clock,
            customerIdp,
            operatorIdp);
        using var customer = CreateClient(server, setup.Cookies);

        string connectionId;
        using (var create = await SendJsonAsync(
                   customer,
                   HttpMethod.Post,
                   $"/api/organizations/{setup.OrganizationId}/databases/connections",
                   new
                   {
                       name = "Hosted SQL analytics",
                       engine = DatabaseEngines.SqlServer,
                       config = new
                       {
                           host = "1.1.1.1",
                           port = 1433,
                           database = "analytics",
                           username = "reader",
                           tlsServerName = "db.example.com",
                           allowedSchemas = new[] { "dbo" },
                           allowedRelations = new[] { "dbo.items" },
                       },
                   },
                   setup.CsrfToken,
                   idempotencyKey: "hosted-sql-connection-1"))
        {
            var body = await create.Content.ReadAsStringAsync();
            Assert.True(create.StatusCode == HttpStatusCode.Created, body);
            using var doc = JsonDocument.Parse(body);
            connectionId = doc.RootElement.GetProperty("connectionId").GetString()!;
        }

        var secretName = $"vault://databases/{setup.OrganizationId}/{connectionId}";
        using (var status = await customer.GetAsync(
                   $"/api/organizations/{setup.OrganizationId}/databases/connections/{connectionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            using var doc = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
            Assert.False(doc.RootElement.GetProperty("secretSet").GetBoolean());
        }

        const string firstSecret = "hosted-database-secret-one";
        using (var set = await SendJsonAsync(
                   customer,
                   HttpMethod.Put,
                   $"/api/organizations/{setup.OrganizationId}/databases/connections/{connectionId}/secret",
                   new { secret = firstSecret },
                   setup.CsrfToken,
                   idempotencyKey: "hosted-secret-set-1"))
        {
            var body = await set.Content.ReadAsStringAsync();
            Assert.True(set.StatusCode == HttpStatusCode.OK, body);
            Assert.Contains("\"secretSet\":true", body, StringComparison.Ordinal);
            Assert.DoesNotContain(firstSecret, body, StringComparison.Ordinal);
        }

        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_tenant_secrets
            WHERE organization_id = @org
              AND secret_name = @name
              AND status = N'active'
              AND version = 1
              AND key_id = N'k1';
            """,
            ("@org", setup.OrganizationId),
            ("@name", secretName)));
        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_tenant_secret_audit
            WHERE organization_id = @org
              AND secret_name = @name
              AND action = N'secret.put'
              AND outcome = N'succeeded';
            """,
            ("@org", setup.OrganizationId),
            ("@name", secretName)));
        var storedCiphertext = await ReadCiphertextAsync(scope, setup.OrganizationId, secretName);
        Assert.NotEmpty(storedCiphertext);
        Assert.False(storedCiphertext.SequenceEqual(Encoding.UTF8.GetBytes(firstSecret)));

        using (var status = await customer.GetAsync(
                   $"/api/organizations/{setup.OrganizationId}/databases/connections/{connectionId}/secret"))
        {
            var body = await status.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            Assert.Contains("\"secretSet\":true", body, StringComparison.Ordinal);
            Assert.DoesNotContain(firstSecret, body, StringComparison.Ordinal);
        }

        const string secondSecret = "hosted-database-secret-two";
        using (var rotate = await SendJsonAsync(
                   customer,
                   HttpMethod.Put,
                   $"/api/organizations/{setup.OrganizationId}/databases/connections/{connectionId}/secret",
                   new { secret = secondSecret },
                   setup.CsrfToken,
                   idempotencyKey: "hosted-secret-set-2"))
        {
            var body = await rotate.Content.ReadAsStringAsync();
            Assert.True(rotate.StatusCode == HttpStatusCode.OK, body);
            Assert.Contains("\"secretSet\":true", body, StringComparison.Ordinal);
            Assert.DoesNotContain(secondSecret, body, StringComparison.Ordinal);
        }

        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_tenant_secrets
            WHERE organization_id = @org
              AND secret_name = @name
              AND status = N'active'
              AND version = 2;
            """,
            ("@org", setup.OrganizationId),
            ("@name", secretName)));
        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_tenant_secret_audit
            WHERE organization_id = @org
              AND secret_name = @name
              AND action = N'secret.rotate'
              AND outcome = N'succeeded';
            """,
            ("@org", setup.OrganizationId),
            ("@name", secretName)));
        var rotatedCiphertext = await ReadCiphertextAsync(scope, setup.OrganizationId, secretName);
        Assert.NotEqual(storedCiphertext, rotatedCiphertext);
        Assert.False(rotatedCiphertext.SequenceEqual(Encoding.UTF8.GetBytes(secondSecret)));

        using (var remove = await SendJsonAsync(
                   customer,
                   HttpMethod.Delete,
                   $"/api/organizations/{setup.OrganizationId}/databases/connections/{connectionId}/secret",
                   null,
                   setup.CsrfToken,
                   idempotencyKey: "hosted-secret-set-3"))
        {
            var body = await remove.Content.ReadAsStringAsync();
            Assert.True(remove.StatusCode == HttpStatusCode.OK, body);
            Assert.Contains("\"secretSet\":false", body, StringComparison.Ordinal);
            Assert.Contains("\"removed\":true", body, StringComparison.Ordinal);
        }

        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_tenant_secrets
            WHERE organization_id = @org
              AND secret_name = @name
              AND status = N'revoked';
            """,
            ("@org", setup.OrganizationId),
            ("@name", secretName)));
        Assert.Empty(await ReadCiphertextAsync(scope, setup.OrganizationId, secretName));
        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_tenant_secret_audit
            WHERE organization_id = @org
              AND secret_name = @name
              AND action = N'secret.revoke'
              AND outcome = N'succeeded';
            """,
            ("@org", setup.OrganizationId),
            ("@name", secretName)));

        using (var status = await customer.GetAsync(
                   $"/api/organizations/{setup.OrganizationId}/databases/connections/{connectionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            using var doc = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
            Assert.False(doc.RootElement.GetProperty("secretSet").GetBoolean());
        }
    }

    [Phase3SqlServerFact]
    public async Task Hosted_shared_sql_idempotency_replays_project_creation_after_host_restart()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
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
        var environment = SqlEnvironment(scope);
        environment[HostedSharedStateFlags.VariableName(HostedSharedStateFlags.Idempotency)] = "true";
        const string key = "hosted-shared-idem-1";
        const string projectName = "Shared SQL idempotency project";

        HostedRouteSetup setup;
        string projectId;
        var port = FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        await using (var server = await new WebCommand().StartAsync(BuildOptions(
                         temp.Path,
                         port,
                         baseUrl,
                         HostedIdentityOptions(customerIdp, operatorIdp, clock, baseUrl),
                         new HostedDataPlaneOptions
                         {
                             Enabled = true,
                             DataDirectory = temp.Path,
                             Environment = name =>
                                 environment.TryGetValue(name, out var value) ? value : null,
                             TimeProvider = new TestTimeProvider(clock),
                         })))
        {
            setup = await SetUpAccountAsync(server, temp.Path, clock, customerIdp, operatorIdp);
            using var customer = CreateClient(server, setup.Cookies);

            using (var created = await SendJsonAsync(
                       customer,
                       HttpMethod.Post,
                       "/api/projects",
                       new { name = projectName },
                       setup.CsrfToken,
                       idempotencyKey: key))
            {
                var body = await created.Content.ReadAsStringAsync();
                Assert.True(created.StatusCode == HttpStatusCode.Created, body);
                using var doc = JsonDocument.Parse(body);
                projectId = doc.RootElement.GetProperty("projectId").GetString()!;
            }

            using (var replay = await SendJsonAsync(
                       customer,
                       HttpMethod.Post,
                       "/api/projects",
                       new { name = projectName },
                       setup.CsrfToken,
                       idempotencyKey: key))
            {
                var body = await replay.Content.ReadAsStringAsync();
                Assert.True(replay.StatusCode == HttpStatusCode.Created, body);
                Assert.Equal(
                    "true",
                    replay.Headers.GetValues("Idempotency-Replayed").Single());
                using var doc = JsonDocument.Parse(body);
                Assert.Equal(projectId, doc.RootElement.GetProperty("projectId").GetString());
            }

            Assert.Equal(1, await CountAsync(
                scope,
                setup.OrganizationId,
                """
                SELECT COUNT(*)
                FROM dbo.hosted_shared_idempotency_keys
                WHERE scope_kind = N'tenant'
                  AND scope_id = @org
                  AND idempotency_key = @key
                  AND state = N'completed'
                  AND response_status = 201;
                """,
                ("@org", setup.OrganizationId),
                ("@key", key)));
            Assert.Contains(
                projectId,
                Encoding.UTF8.GetString(await ReadResponseBodyAsync(
                    scope,
                    setup.OrganizationId,
                    key)),
                StringComparison.Ordinal);
        }

        var restartedPort = FreePort();
        var restartedBaseUrl = $"https://127.0.0.1:{restartedPort}";
        await using (var restarted = await new WebCommand().StartAsync(BuildOptions(
                         temp.Path,
                         restartedPort,
                         restartedBaseUrl,
                         HostedIdentityOptions(
                             customerIdp,
                             operatorIdp,
                             clock,
                             restartedBaseUrl),
                         new HostedDataPlaneOptions
                         {
                             Enabled = true,
                             DataDirectory = temp.Path,
                             Environment = name =>
                                 environment.TryGetValue(name, out var value) ? value : null,
                             TimeProvider = new TestTimeProvider(clock),
                         })))
        {
            using var customer = CreateClient(restarted, setup.Cookies);
            using var replay = await SendJsonAsync(
                customer,
                HttpMethod.Post,
                "/api/projects",
                new { name = projectName },
                setup.CsrfToken,
                idempotencyKey: key);
            var body = await replay.Content.ReadAsStringAsync();
            Assert.True(replay.StatusCode == HttpStatusCode.Created, body);
            Assert.Equal("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
            using var doc = JsonDocument.Parse(body);
            Assert.Equal(projectId, doc.RootElement.GetProperty("projectId").GetString());
        }

        Assert.Equal(1, await CountAsync(
            scope,
            setup.OrganizationId,
            """
            SELECT COUNT(*)
            FROM dbo.hosted_shared_idempotency_keys
            WHERE scope_kind = N'tenant'
              AND scope_id = @org
              AND idempotency_key = @key
              AND state = N'completed';
            """,
            ("@org", setup.OrganizationId),
            ("@key", key)));
    }

    [Phase3SqlServerFact]
    public async Task Hosted_shared_sql_rate_limit_counts_and_blocks_requests_after_host_restart()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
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
        var environment = SqlEnvironment(scope);
        var rateLimit = new HostRateLimitOptions
        {
            Enabled = true,
            RequestsPerMinute = 3,
            ExpensiveRequestsPerMinute = 60,
            WindowSeconds = 300,
            AuditAfterRejections = 5,
        };

        HostedRouteSetup setup;
        var setupPort = FreePort();
        var setupBaseUrl = $"https://127.0.0.1:{setupPort}";
        await using (var setupServer = await new WebCommand().StartAsync(BuildOptions(
                         temp.Path,
                         setupPort,
                         setupBaseUrl,
                         HostedIdentityOptions(customerIdp, operatorIdp, clock, setupBaseUrl),
                         new HostedDataPlaneOptions
                         {
                             Enabled = true,
                             DataDirectory = temp.Path,
                             Environment = name =>
                                 environment.TryGetValue(name, out var value) ? value : null,
                             TimeProvider = new TestTimeProvider(clock),
                         })))
        {
            setup = await SetUpAccountAsync(
                setupServer,
                temp.Path,
                clock,
                customerIdp,
                operatorIdp);
        }

        environment[HostedSharedStateFlags.VariableName(HostedSharedStateFlags.RateLimit)] = "true";
        var port = FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        await using (var server = await new WebCommand().StartAsync(BuildOptions(
                         temp.Path,
                         port,
                         baseUrl,
                         HostedIdentityOptions(customerIdp, operatorIdp, clock, baseUrl),
                         new HostedDataPlaneOptions
                         {
                             Enabled = true,
                             DataDirectory = temp.Path,
                             Environment = name =>
                                 environment.TryGetValue(name, out var value) ? value : null,
                             TimeProvider = new TestTimeProvider(clock),
                         },
                         rateLimit)))
        {
            using var customer = CreateClient(server, setup.Cookies);

            for (var index = 0; index < 3; index++)
            {
                using var allowed = await customer.GetAsync("/api/projects");
                Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            }

            using var limited = await customer.GetAsync("/api/projects");
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.True(limited.Headers.RetryAfter is not null);
            Assert.Contains("rate_limited", await limited.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var counts = await ReadRateLimitCountsAsync(scope, setup.OrganizationId);
            Assert.Equal(3, counts.RequestCount);
            Assert.Equal(1, counts.RejectedCount);
        }

        var restartedPort = FreePort();
        var restartedBaseUrl = $"https://127.0.0.1:{restartedPort}";
        await using (var restarted = await new WebCommand().StartAsync(BuildOptions(
                         temp.Path,
                         restartedPort,
                         restartedBaseUrl,
                         HostedIdentityOptions(
                             customerIdp,
                             operatorIdp,
                             clock,
                             restartedBaseUrl),
                         new HostedDataPlaneOptions
                         {
                             Enabled = true,
                             DataDirectory = temp.Path,
                             Environment = name =>
                                 environment.TryGetValue(name, out var value) ? value : null,
                             TimeProvider = new TestTimeProvider(clock),
                         },
                         rateLimit)))
        {
            using var customer = CreateClient(restarted, setup.Cookies);
            using var limited = await customer.GetAsync("/api/projects");
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.True(limited.Headers.RetryAfter is not null);
            Assert.Contains("rate_limited", await limited.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var afterRestart = await ReadRateLimitCountsAsync(scope, setup.OrganizationId);
        Assert.Equal(3, afterRestart.RequestCount);
        Assert.Equal(2, afterRestart.RejectedCount);
    }

    private static Dictionary<string, string> SqlEnvironment(Phase3SqlServerTestScope scope)
    {
        var settings = Phase3SqlServerTestSettings.TryCreate()!;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HostedDataPlaneOptions.SqlServerHostVariable] = settings.Host,
            [HostedDataPlaneOptions.SqlServerPortVariable] =
                settings.Port.ToString(CultureInfo.InvariantCulture),
            [HostedDataPlaneOptions.SqlServerDatabaseVariable] = scope.Database,
            [HostedDataPlaneOptions.SqlServerUsernameVariable] = settings.Username,
            [HostedDataPlaneOptions.SqlServerPasswordVariable] = settings.Password,
            [HostedDataPlaneOptions.SqlServerTrustCertificateVariable] = "true",
        };
    }

    private static WebCommandOptions BuildOptions(
        string dataDirectory,
        int port,
        string baseUrl,
        HostedIdentityOptions hostedIdentity,
        HostedDataPlaneOptions hostedDataPlane,
        HostRateLimitOptions? rateLimit = null,
        DatabaseHostPolicy? databasePolicy = null) =>
        new()
        {
            Host = "127.0.0.1",
            Port = port,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = dataDirectory,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(dataDirectory, "no-ui"),
            RateLimit = rateLimit ?? new HostRateLimitOptions(),
            HostedIdentity = hostedIdentity,
            HostedDataPlane = hostedDataPlane,
            DatabasePolicy = databasePolicy,
        };

    private static HostedIdentityOptions HostedIdentityOptions(
        HostedInMemoryTestIdP customerIdp,
        HostedInMemoryTestIdP operatorIdp,
        IPlatformClock clock,
        string baseUrl) => new()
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
        OidcTransport = new CompositeIdpTransport(customerIdp, operatorIdp),
        Clock = clock,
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

    private static DatabaseHostPolicy DatabasePolicy() =>
        new(
            [],
            [new DatabaseNetworkTarget(
                DatabaseEngines.SqlServer,
                "1.1.1.1",
                1433,
                ["1.1.1.1"],
                AllowPrivateNetwork: false,
                [])]);

    private static async Task<HostedRouteSetup> SetUpAccountAsync(
        WebServerHandle server,
        string dataDirectory,
        PlatformTestClock clock,
        HostedInMemoryTestIdP customerIdp,
        HostedInMemoryTestIdP operatorIdp)
    {
        var localCookies = new CookieContainer();
        using var local = CreateClient(server, localCookies);
        using (var localLogin = await local.PostAsJsonAsync(
                   "/api/auth/login",
                   new { name = "owner", password = "correct horse battery" }))
        {
            Assert.Equal(HttpStatusCode.OK, localLogin.StatusCode);
        }

        var localCsrf = localCookies.GetCookies(server.BaseAddress)[SecurityService.CsrfCookie]!.Value;
        string organizationId;
        using (var organizationResponse = await SendJsonAsync(
                   local,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Hosted SQL Route Organization", description = "SQL acceptance test" },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, organizationResponse.StatusCode);
            using var doc = JsonDocument.Parse(await organizationResponse.Content.ReadAsStringAsync());
            organizationId = doc.RootElement.GetProperty("organizationId").GetString()!;
        }

        var hostedData = Path.Combine(dataDirectory, "hosted-data");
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
                organizationId,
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

        var customerCookies = new CookieContainer();
        using (var customer = CreateClient(server, customerCookies))
        {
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
        }

        using (var addOrganizationRole = await SendJsonAsync(
                   local,
                   HttpMethod.Post,
                   $"/api/organizations/{organizationId}/members",
                   new { userId = customerUserId, roles = new[] { RbacRoles.Administrator } },
                   localCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, addOrganizationRole.StatusCode);
        }

        var csrf = customerCookies.GetCookies(server.BaseAddress)[
            HostedIdentityHost.CustomerCsrfCookie]!.Value;
        return new HostedRouteSetup(customerCookies, organizationId, csrf);
    }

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
        object? body,
        string? csrf,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (!string.IsNullOrWhiteSpace(csrf))
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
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

    private static HttpClient CreateClient(WebServerHandle server, CookieContainer cookies)
    {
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
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<SqlConnection> OpenQueryAsync(
        Phase3SqlServerTestScope scope,
        string organizationId)
    {
        var connection = new SqlConnection(scope.OwnerOptions.CreateConnectionString());
        await connection.OpenAsync();
        await CronusFlowSqlServerTenantContext.SetAsync(
            connection,
            CronusFlowSqlServerTenantScope.FromVerifiedJob(
                organizationId,
                "hosted-route-sql-acceptance"));
        return connection;
    }

    private static async Task<int> CountAsync(
        Phase3SqlServerTestScope scope,
        string organizationId,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenQueryAsync(scope, organizationId);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        }

        return Convert.ToInt32(
            await command.ExecuteScalarAsync(),
            CultureInfo.InvariantCulture);
    }

    private static async Task<byte[]> ReadCiphertextAsync(
        Phase3SqlServerTestScope scope,
        string organizationId,
        string secretName)
    {
        await using var connection = await OpenQueryAsync(scope, organizationId);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1) ciphertext
            FROM dbo.hosted_tenant_secrets
            WHERE organization_id = @org
              AND secret_name = @name;
            """;
        command.Parameters.AddWithValue("@org", organizationId);
        command.Parameters.AddWithValue("@name", secretName);
        var value = await command.ExecuteScalarAsync();
        Assert.IsType<byte[]>(value);
        return (byte[])value!;
    }

    private static async Task<byte[]> ReadResponseBodyAsync(
        Phase3SqlServerTestScope scope,
        string organizationId,
        string idempotencyKey)
    {
        await using var connection = await OpenQueryAsync(scope, organizationId);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1) response_body
            FROM dbo.hosted_shared_idempotency_keys
            WHERE scope_kind = N'tenant'
              AND scope_id = @org
              AND idempotency_key = @key
              AND state = N'completed';
            """;
        command.Parameters.AddWithValue("@org", organizationId);
        command.Parameters.AddWithValue("@key", idempotencyKey);
        var value = await command.ExecuteScalarAsync();
        Assert.IsType<byte[]>(value);
        return (byte[])value!;
    }

    private static async Task<(int RequestCount, int RejectedCount)> ReadRateLimitCountsAsync(
        Phase3SqlServerTestScope scope,
        string organizationId)
    {
        await using var connection = await OpenQueryAsync(scope, organizationId);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(SUM(request_count), 0), COALESCE(SUM(rejected_count), 0)
            FROM dbo.hosted_shared_rate_limits
            WHERE scope_kind = N'tenant'
              AND scope_id = @org
              AND policy = N'api';
            """;
        command.Parameters.AddWithValue("@org", organizationId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt32(0), reader.GetInt32(1));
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

    private sealed record HostedRouteSetup(
        CookieContainer Cookies,
        string OrganizationId,
        string CsrfToken);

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
                "cronusflow-hosted-sql-routes-" + Guid.NewGuid().ToString("N"));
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
