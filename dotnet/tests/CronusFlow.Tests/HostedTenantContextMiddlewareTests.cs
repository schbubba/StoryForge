using System.Net;
using System.Text;
using System.Text.Json;
using CronusFlow.App.Web;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedTenantContextMiddlewareTests
{
    private static readonly byte[] SigningKey =
        Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

    [Fact]
    public async Task Hosted_session_middleware_sets_tenant_scope_for_hosted_route_groups()
    {
        using var temp = new TempDirectory();
        var clock = new PlatformTestClock(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var customerIssuer = "https://idp.example/customer";
        var operatorIssuer = "https://idp.example/operators";
        var webOptions = new WebCommandOptions
        {
            Mode = CronusFlow.App.Security.SecurityMode.Network,
            DataDirectory = temp.Path,
            HostedIdentity = HostedIdentityOptions(customerIssuer, operatorIssuer, clock),
        };
        var identity = await HostedIdentityHost.CreateAsync(webOptions);
        await SetupHostedMembershipAsync(temp.Path, customerIssuer, operatorIssuer, clock);

        var sessions = new HostedSessionStore(
            Path.Combine(temp.Path, "hosted-data", "hosted-sessions.db"),
            clock);
        await sessions.InitializeAsync();
        var userId = HostedUserIds.Derive(customerIssuer, "customer-1");
        var tokens = await sessions.CreateAsync(
            new CreateHostedSessionRequest
            {
                Plane = IdentityPlanes.Customer,
                Issuer = customerIssuer,
                Subject = "customer-1",
                UserId = userId,
                Email = "owner@example.com",
                EmailVerified = true,
                DisplayName = "Customer Owner",
                MfaVerified = true,
                AuthTime = clock.UtcNow,
                Lifetime = TimeSpan.FromHours(1),
            });

        var objectRoot = Path.Combine(temp.Path, "objects");
        await using var hosted = await HostedDataPlaneHost.CreateAsync(
            new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = temp.Path,
                Environment = _ => null,
                ObjectStorage = new HostedObjectStorageOptions
                {
                    Enabled = true,
                    RootDirectory = objectRoot,
                    SigningKey = SigningKey,
                    PublicBaseUrl = "https://objects.example.test",
                },
                TimeProvider = new FixedTimeProvider(clock),
            });

        var scope = new ObjectStorageScope("acc_host", "org_host");
        await hosted.ObjectStorage!.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/a.txt",
                Encoding.UTF8.GetBytes("hosted object"),
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "middleware-object-1234",
            CancellationToken.None);
        var signed = await hosted.ObjectStorage.CreateDownloadUrlAsync(
            scope,
            "artifacts/a.txt",
            clock.UtcNow,
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        var signedPath = new Uri(signed.Url).PathAndQuery;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        HostedTenantContextMiddleware.Use(app, identity, hosted, new FixedTimeProvider(clock));
        app.Use(async (context, next) =>
        {
            var current = TenantContextScope.Current;
            context.Response.Headers["X-Middleware-Scope"] = current is null
                ? "none"
                : $"{current.AccountId}:{current.OrganizationId}";
            await next(context).ConfigureAwait(false);
        });
        app.MapPost(
            "/api/projects/{projectId}/uploads",
            (HttpContext context) => Probe(context));
        app.MapGet(
            "/api/projects/{projectId}/uploads",
            (HttpContext context) => Probe(context));
        app.MapPost("/api/runs", (HttpContext context) => Probe(context));
        app.MapPut(
            "/api/organizations/{organizationId}/databases/connections/{connectionId}/secret",
            (HttpContext context) =>
            {
                var current = TenantContextScope.Current;
                if (current is null)
                {
                    return Probe(context);
                }

                var verifiedOrganization = HostedSecretTenant.RequireOrganization(
                    current.OrganizationId);
                return Results.Json(new
                {
                    accountId = current.AccountId,
                    organizationId = current.OrganizationId,
                    principalId = current.PrincipalId,
                    requestId = current.RequestId,
                    secretOrganizationId = verifiedOrganization,
                });
            });
        app.MapPost(
            "/api/internal/hosted/exports",
            (HttpContext context) => Probe(context));
        app.MapGet(
            "/objects/{signedToken}",
            (HttpContext context) => Probe(context));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        var cookie = $"{HostedIdentityHost.CustomerSessionCookie}={tokens.SessionToken}; "
            + $"{HostedIdentityHost.CustomerCsrfCookie}={tokens.CsrfToken}";

        foreach (var route in new[]
                 {
                     ("GET", "/api/projects/p1/uploads", false),
                     ("POST", "/api/projects/p1/uploads", true),
                     ("POST", "/api/runs", true),
                     ("PUT", "/api/organizations/org_host/databases/connections/c1/secret", true),
                     ("POST", "/api/internal/hosted/exports", true),
                 })
        {
            using var request = new HttpRequestMessage(new HttpMethod(route.Item1), route.Item2)
            {
                Content = route.Item2 == "/api/projects/p1/uploads"
                    ? null
                    : new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            AddHostedSession(request, cookie, tokens.CsrfToken, route.Item3);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertScope(await response.Content.ReadAsStringAsync(), userId);
            Assert.Equal(
                "acc_host:org_host",
                response.Headers.GetValues("X-Middleware-Scope").Single());
        }

        using (var objectRequest = new HttpRequestMessage(HttpMethod.Get, signedPath))
        {
            AddHostedSession(objectRequest, cookie, tokens.CsrfToken, includeCsrf: false);
            using var response = await client.SendAsync(objectRequest);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertScope(await response.Content.ReadAsStringAsync(), userId);
            Assert.Equal(
                "acc_host:org_host",
                response.Headers.GetValues("X-Middleware-Scope").Single());
        }

        using (var missingCsrf = new HttpRequestMessage(
                   HttpMethod.Post,
                   "/api/projects/p1/uploads"))
        {
            AddHostedSession(missingCsrf, cookie, tokens.CsrfToken, includeCsrf: false);
            using var response = await client.SendAsync(missingCsrf);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("csrf_invalid", await response.Content.ReadAsStringAsync());
        }

        using (var crossAccount = new HttpRequestMessage(
                   HttpMethod.Post,
                   "/api/internal/hosted/exports")
               {
                   Content = new StringContent("{}", Encoding.UTF8, "application/json"),
               })
        {
            crossAccount.Headers.Add(HostedTenantContextMiddleware.AccountHeader, "acc_other");
            AddHostedSession(crossAccount, cookie, tokens.CsrfToken, includeCsrf: true);
            using var response = await client.SendAsync(crossAccount);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.False(response.Headers.Contains("X-Middleware-Scope"));
        }

        using (var crossOrganization = new HttpRequestMessage(
                   HttpMethod.Post,
                   "/api/internal/hosted/exports")
               {
                   Content = new StringContent("{}", Encoding.UTF8, "application/json"),
               })
        {
            crossOrganization.Headers.Add(
                HostedTenantContextMiddleware.OrganizationHeader,
                "org_other");
            AddHostedSession(crossOrganization, cookie, tokens.CsrfToken, includeCsrf: true);
            using var response = await client.SendAsync(crossOrganization);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(response.Headers.Contains("X-Middleware-Scope"));
        }

        using (var missingSession = new HttpRequestMessage(
                   HttpMethod.Post,
                   "/api/internal/hosted/exports"))
        {
            using var response = await client.SendAsync(missingSession);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Contains("hosted_session_required", await response.Content.ReadAsStringAsync());
        }

        using (var badSession = new HttpRequestMessage(
                   HttpMethod.Get,
                   "/api/projects/p1/uploads"))
        {
            badSession.Headers.Add(
                "Cookie",
                $"{HostedIdentityHost.CustomerSessionCookie}=invalid");
            using var response = await client.SendAsync(badSession);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await app.StopAsync();
    }

    private static IResult Probe(HttpContext context)
    {
        var current = TenantContextScope.Current;
        if (current is null)
        {
            return Results.Json(
                new { error = "tenant_scope_missing" },
                statusCode: StatusCodes.Status403Forbidden);
        }

        return Results.Json(new
        {
            accountId = current.AccountId,
            organizationId = current.OrganizationId,
            principalId = current.PrincipalId,
            requestId = current.RequestId,
        });
    }

    private sealed class FixedTimeProvider(PlatformTestClock clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.UtcNow;
    }

    private static void AssertScope(string body, string expectedUserId)
    {
        using var document = JsonDocument.Parse(body);
        Assert.Equal("acc_host", document.RootElement.GetProperty("accountId").GetString());
        Assert.Equal("org_host", document.RootElement.GetProperty("organizationId").GetString());
        Assert.Equal(expectedUserId, document.RootElement.GetProperty("principalId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(
            document.RootElement.GetProperty("requestId").GetString()));
    }

    private static void AddHostedSession(
        HttpRequestMessage request,
        string cookie,
        string csrf,
        bool includeCsrf)
    {
        request.Headers.Add("Cookie", cookie);
        if (includeCsrf)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }
    }

    private static HostedIdentityOptions HostedIdentityOptions(
        string customerIssuer,
        string operatorIssuer,
        PlatformTestClock clock) => new()
    {
        Enabled = true,
        DataDirectory = "hosted-data",
        SessionDatabasePath = "hosted-sessions.db",
        Customer = Provider(IdentityPlanes.Customer, customerIssuer),
        Operator = Provider(IdentityPlanes.Operator, operatorIssuer),
        Protection = new HostedAuthProtectionOptions
        {
            MaxRequestsPerWindow = 200,
            MaxFailedAttempts = 20,
        },
        Clock = clock,
    };

    private static HostedOidcProviderOptions Provider(string plane, string issuer) => new()
    {
        Plane = plane,
        Authority = issuer,
        Issuer = issuer,
        ClientId = $"cronusflow-{plane}",
        Audience = $"cronusflow-{plane}",
        RedirectUri = $"https://host.example/api/auth/hosted/{plane}/callback",
        AllowedCallbackOrigins = ["https://host.example"],
        Scopes = ["openid", "profile", "email"],
    };

    private static async Task SetupHostedMembershipAsync(
        string dataDirectory,
        string customerIssuer,
        string operatorIssuer,
        PlatformTestClock clock)
    {
        var hostedData = Path.Combine(dataDirectory, "hosted-data");
        var platform = new PlatformControlPlane(
            PlatformModuleDatabase.ResolveDatabasePath(hostedData),
            clock: clock);
        var actor = PlatformActor.Operator("op_owner");
        await platform.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_owner",
                operatorIssuer,
                "owner-subject",
                "Platform Owner",
                "owner@example.com"),
            CancellationToken.None);
        await platform.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                "acc_host",
                "Hosted Account",
                "Hosted Account Ltd",
                "hosted-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "billing@example.com"),
            CancellationToken.None);
        await platform.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(
                "acc_host",
                TenantLifecycleActions.ActivateAccount,
                actor),
            CancellationToken.None);
        await platform.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_host",
                "org_host",
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var userId = HostedUserIds.Derive(customerIssuer, "customer-1");
        await platform.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_host", "amem_host", userId),
            CancellationToken.None);
        await platform.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, "acc_host", "amem_host"),
            CancellationToken.None);
        await platform.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(
                actor,
                "acc_host",
                "amem_host",
                AccountRoles.AccountOwner),
            CancellationToken.None);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-tenant-middleware-" + Guid.NewGuid().ToString("N"));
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
