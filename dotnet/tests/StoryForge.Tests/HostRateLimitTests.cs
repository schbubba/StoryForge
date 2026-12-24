using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using StoryForge.App;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class HostRateLimitTests
{
    private static readonly DateTimeOffset ClockStart =
        new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void General_and_expensive_budgets_are_separate_and_report_retry_after()
    {
        var now = ClockStart;
        var limiter = new HostApiRateLimiter(
            new HostRateLimitOptions
            {
                RequestsPerMinute = 2,
                ExpensiveRequestsPerMinute = 1,
                WindowSeconds = 60,
                AuditAfterRejections = 2,
            },
            clock: () => now);
        var owner = OwnerIdentity();

        Assert.True(Decide(limiter, "GET", "/api/workflows", owner, ref now).Allowed);
        Assert.True(Decide(limiter, "GET", "/api/workflows", owner, ref now).Allowed);
        var firstRejected = Decide(limiter, "GET", "/api/workflows", owner, ref now);
        Assert.False(firstRejected.Allowed);
        Assert.Equal("api", firstRejected.Policy);
        Assert.Equal(2, firstRejected.Limit);
        Assert.Equal(60, firstRejected.RetryAfterSeconds);
        Assert.False(firstRejected.ShouldAudit);
        var secondRejected = Decide(limiter, "GET", "/api/workflows", owner, ref now);
        Assert.False(secondRejected.Allowed);
        Assert.True(secondRejected.ShouldAudit);
        Assert.Equal(2, secondRejected.RejectedCount);

        var firstExpensive = Decide(
            limiter,
            "POST",
            "/api/batches",
            owner,
            ref now);
        Assert.True(firstExpensive.Allowed);
        Assert.True(firstExpensive.Expensive);
        Assert.Equal("expensive", firstExpensive.Policy);
        Assert.Equal(1, firstExpensive.Limit);
        var blockedExpensive = Decide(
            limiter,
            "POST",
            "/api/batches",
            owner,
            ref now);
        Assert.False(blockedExpensive.Allowed);
        Assert.Equal("expensive", blockedExpensive.Policy);
        Assert.Equal(60, blockedExpensive.RetryAfterSeconds);
    }

    [Fact]
    public void Anonymous_keys_use_the_socket_address_and_ignore_forwarded_headers()
    {
        var now = ClockStart;
        var limiter = new HostApiRateLimiter(
            new HostRateLimitOptions
            {
                RequestsPerMinute = 1,
                ExpensiveRequestsPerMinute = 1,
                WindowSeconds = 60,
                AuditAfterRejections = 10,
            },
            clock: () => now);

        var first = Context("GET", "/api/info", "10.0.0.1");
        first.Request.Headers["X-Forwarded-For"] = "198.51.100.1";
        Assert.True(limiter.Decide(first.Request, null, now).Allowed);

        var second = Context("GET", "/api/info", "10.0.0.1");
        second.Request.Headers["X-Forwarded-For"] = "198.51.100.2";
        Assert.False(limiter.Decide(second.Request, null, now).Allowed);

        var otherAddress = Context("GET", "/api/info", "10.0.0.2");
        Assert.True(limiter.Decide(otherAddress.Request, null, now).Allowed);

        foreach (var (method, path) in new[]
                 {
                     ("GET", "/api/health"),
                     ("GET", "/api/health/ready"),
                     ("GET", "/api/health/ready/summary"),
                     ("POST", "/api/auth/login"),
                     ("GET", "/pair"),
                     ("POST", "/mcp"),
                     ("GET", "/openapi.app.json"),
                     ("POST", "/api/operations/integrations/inbound/test"),
                     ("GET", "/assets/index.js"),
                 })
        {
            var exempt = Context(method, path, "10.0.0.9");
            Assert.True(HostApiRateLimiter.IsExempt(exempt.Request), path);
            Assert.True(limiter.Decide(exempt.Request, null, now).Allowed, path);
        }

        foreach (var (method, path) in new[]
                 {
                     ("GET", "/api/workflows"),
                     ("GET", "/api/info"),
                     ("POST", "/api/auth/setup"),
                 })
        {
            Assert.False(
                HostApiRateLimiter.IsExempt(Context(method, path, "10.0.0.9").Request),
                path);
        }
    }

    [Fact]
    public void Window_resets_and_expensive_classification_covers_streaming_routes()
    {
        var now = ClockStart;
        var limiter = new HostApiRateLimiter(
            new HostRateLimitOptions
            {
                RequestsPerMinute = 1,
                ExpensiveRequestsPerMinute = 100,
                WindowSeconds = 30,
                AuditAfterRejections = 10,
            },
            clock: () => now);

        Assert.True(Decide(limiter, "GET", "/api/workflows", null, ref now).Allowed);
        var blocked = Decide(limiter, "GET", "/api/workflows", null, ref now);
        Assert.False(blocked.Allowed);
        Assert.Equal(30, blocked.RetryAfterSeconds);
        now = now.AddSeconds(31);
        Assert.True(Decide(limiter, "GET", "/api/workflows", null, ref now).Allowed);

        var expensive = new (string Method, string Path)[]
        {
            ("POST", "/api/runs"),
            ("POST", "/api/batches"),
            ("POST", "/api/projects/p1/uploads"),
            ("POST", "/api/projects/p1/exports"),
            ("POST", "/api/runs/r1/retry"),
            ("POST", "/api/runs/r1/resume"),
            ("GET", "/api/runs/r1/events"),
            ("GET", "/api/operations/events/stream"),
            ("GET", "/api/artifacts/a1/versions/1/content"),
            ("GET", "/api/exports/e1"),
            ("GET", "/api/projects/p1/uploads/a1"),
        };
        foreach (var (method, path) in expensive)
        {
            Assert.True(
                HostApiRateLimiter.IsExpensiveRequest(Context(method, path, "10.0.0.1").Request),
                path);
        }

        foreach (var (method, path) in new[]
                 {
                     ("GET", "/api/workflows"),
                     ("GET", "/api/runs"),
                     ("POST", "/api/projects"),
                     ("GET", "/api/projects/p1/runs"),
                 })
        {
            Assert.False(
                HostApiRateLimiter.IsExpensiveRequest(Context(method, path, "10.0.0.1").Request),
                path);
        }

        var stream = limiter.Decide(
            Context("GET", "/api/operations/events/stream", "10.0.0.1").Request,
            null,
            now);
        Assert.True(stream.Expensive);
        Assert.Equal("expensive", stream.Policy);
        Assert.Equal(100, stream.Limit);
    }

    [Fact]
    public void Concurrent_admission_counts_are_exact()
    {
        var limiter = new HostApiRateLimiter(
            new HostRateLimitOptions
            {
                RequestsPerMinute = 50,
                ExpensiveRequestsPerMinute = 50,
                WindowSeconds = 60,
                AuditAfterRejections = 1000,
            },
            clock: () => ClockStart);
        var owner = OwnerIdentity();
        var allowed = new bool[200];

        Parallel.For(0, allowed.Length, index =>
        {
            var context = Context("GET", "/api/workflows", "10.0.0.5");
            allowed[index] = limiter.Decide(context.Request, owner, ClockStart).Allowed;
        });

        Assert.Equal(50, allowed.Count(value => value));
        Assert.Equal(150, allowed.Count(value => !value));
    }

    [Fact]
    public async Task Rejection_writes_problem_details_and_safe_sustained_audit()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "storyforge-rate-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var now = ClockStart;
            var service = new AuditService(
                new AuditStore(Path.Combine(directory, "audit.db")));
            var trail = new AuditTrail(service);
            var limiter = new HostApiRateLimiter(
                new HostRateLimitOptions
                {
                    RequestsPerMinute = 1,
                    ExpensiveRequestsPerMinute = 1,
                    WindowSeconds = 30,
                    AuditAfterRejections = 2,
                },
                trail,
                clock: () => now);
            var owner = OwnerIdentity();

            var first = Context("GET", "/api/workflows", "10.0.0.1");
            Assert.True(await limiter.TryAdmitAsync(first, owner));
            await using (var stream = new MemoryStream())
            {
                var second = Context("GET", "/api/workflows", "10.0.0.1");
                second.Response.Body = stream;
                second.Request.Headers.Authorization = "Bearer super-secret-token";
                Assert.False(await limiter.TryAdmitAsync(second, owner));
                Assert.Equal(StatusCodes.Status429TooManyRequests, second.Response.StatusCode);
                Assert.StartsWith(
                    "application/problem+json",
                    second.Response.ContentType,
                    StringComparison.Ordinal);
                Assert.Equal("30", second.Response.Headers.RetryAfter.ToString());
                stream.Position = 0;
                using var problem = JsonDocument.Parse(
                    new StreamReader(stream, Encoding.UTF8).ReadToEnd());
                Assert.Equal(
                    "https://storyforge.local/problems/host-rate-limited",
                    problem.RootElement.GetProperty("type").GetString());
                Assert.Equal("Too many requests", problem.RootElement.GetProperty("title").GetString());
                Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
                Assert.Equal("rate_limited", problem.RootElement.GetProperty("code").GetString());
                Assert.False(string.IsNullOrWhiteSpace(
                    problem.RootElement.GetProperty("traceId").GetString()));
            }

            await using (var stream = new MemoryStream())
            {
                var third = Context("GET", "/api/workflows", "10.0.0.1");
                third.Response.Body = stream;
                Assert.False(await limiter.TryAdmitAsync(third, owner));
            }

            var events = service.Query(new AuditQuery(EventType: "rate_limit.exceeded"));
            var auditEvent = Assert.Single(events.Items);
            var metadata = auditEvent.Metadata.GetRawText();
            Assert.Contains("\"policy\":\"api\"", metadata, StringComparison.Ordinal);
            Assert.Contains("\"limit\":1", metadata, StringComparison.Ordinal);
            Assert.Contains("\"windowSeconds\":30", metadata, StringComparison.Ordinal);
            Assert.Contains("\"rejectedCount\":2", metadata, StringComparison.Ordinal);
            Assert.Contains("\"routeGroup\":\"workflows\"", metadata, StringComparison.Ordinal);
            Assert.DoesNotContain("super-secret-token", metadata, StringComparison.Ordinal);
            Assert.DoesNotContain("10.0.0.1", metadata, StringComparison.Ordinal);
            Assert.DoesNotContain("/api/workflows", metadata, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Temporary cleanup must not hide a test failure.
            }
        }
    }

    [Fact]
    public void Persistent_login_limiter_shares_state_expires_and_resets()
    {
        using var data = new TempDirectory();
        var now = ClockStart;
        var limiter = new LoginLimiter(data.Path, "login", () => now);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            limiter.Fail("127.0.0.1");
        }

        Assert.True(limiter.IsLocked("127.0.0.1"));
        Assert.True(new LoginLimiter(data.Path, "login", () => now).IsLocked("127.0.0.1"));
        now = now.AddSeconds(61);
        Assert.False(limiter.IsLocked("127.0.0.1"));

        for (var attempt = 0; attempt < 5; attempt++)
        {
            limiter.Fail("127.0.0.1");
        }

        limiter.Succeed("127.0.0.1");
        Assert.False(limiter.IsLocked("127.0.0.1"));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            limiter.Fail("127.0.0.1");
        }

        limiter.Reset();
        Assert.False(limiter.IsLocked("127.0.0.1"));
        Assert.False(new LoginLimiter(data.Path, "login", () => now).IsLocked("127.0.0.1"));
    }

    [Fact]
    public async Task Persistent_login_limiter_serializes_concurrent_instances()
    {
        using var data = new TempDirectory();
        var now = ClockStart;
        var first = new LoginLimiter(data.Path, "login", () => now);
        var second = new LoginLimiter(data.Path, "login", () => now);
        var failures = Enumerable.Range(0, 8)
            .Select(index => Task.Run(() =>
                (index % 2 == 0 ? first : second).Fail("10.0.0.1")))
            .ToArray();

        await Task.WhenAll(failures);

        Assert.True(first.IsLocked("10.0.0.1"));
        Assert.True(second.IsLocked("10.0.0.1"));
    }

    [Fact]
    public void Rate_limit_configuration_binds_and_validates()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:RateLimiting:Enabled"] = "true",
                ["StoryForge:RateLimiting:RequestsPerMinute"] = "7",
                ["StoryForge:RateLimiting:ExpensiveRequestsPerMinute"] = "2",
                ["StoryForge:RateLimiting:MaxConcurrentStreamsPerPrincipal"] = "2",
                ["StoryForge:RateLimiting:WindowSeconds"] = "15",
                ["StoryForge:RateLimiting:AuditAfterRejections"] = "3",
            })
            .Build();
        var options = AppSetup.BindRateLimitOptions(configuration);
        Assert.True(options.Enabled);
        Assert.Equal(7, options.RequestsPerMinute);
        Assert.Equal(2, options.ExpensiveRequestsPerMinute);
        Assert.Equal(2, options.MaxConcurrentStreamsPerPrincipal);
        Assert.Equal(15, options.WindowSeconds);
        Assert.Equal(3, options.AuditAfterRejections);

        var defaults = AppSetup.BindRateLimitOptions(new ConfigurationBuilder().Build());
        Assert.Equal(600, defaults.RequestsPerMinute);
        Assert.Equal(60, defaults.ExpensiveRequestsPerMinute);
        Assert.Equal(4, defaults.MaxConcurrentStreamsPerPrincipal);

        var invalid = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:RateLimiting:RequestsPerMinute"] = "0",
            })
            .Build();
        Assert.Throws<ArgumentException>(() => AppSetup.BindRateLimitOptions(invalid));
    }

    [Fact]
    public async Task Operations_event_stream_caps_concurrent_streams_and_releases_the_slot()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(
            data.Path,
            new HostRateLimitOptions
            {
                RequestsPerMinute = 100,
                ExpensiveRequestsPerMinute = 100,
                MaxConcurrentStreamsPerPrincipal = 1,
                WindowSeconds = 60,
                AuditAfterRejections = 100,
            });
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        using (var createUser = await SendJsonAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations/org_local/users",
                   new
                   {
                       displayName = "Viewer",
                       loginName = "viewer",
                       password = "viewer password 12345",
                       roles = new[] { "viewer" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
        }

        using var viewer = Client(server);
        var (viewerLogin, _) = await LoginAsync(
            viewer, "viewer", "viewer password 12345");
        Assert.Equal(HttpStatusCode.OK, viewerLogin.StatusCode);

        using var firstCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var first = await owner.GetAsync(
            "/api/operations/events/stream",
            HttpCompletionOption.ResponseHeadersRead,
            firstCts.Token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(
            "text/event-stream",
            first.Content.Headers.ContentType?.MediaType);

        using (var rejectionCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        using (var rejected = await owner.GetAsync(
                   "/api/operations/events/stream",
                   rejectionCts.Token))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.Equal("1", rejected.Headers.RetryAfter?.ToString());
            Assert.StartsWith(
                "application/problem+json",
                rejected.Content.Headers.ContentType?.ToString(),
                StringComparison.Ordinal);
            var text = await rejected.Content.ReadAsStringAsync();
            Assert.True(text.Length < 1024);
            using var problem = JsonDocument.Parse(text);
            Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("rate_limited", problem.RootElement.GetProperty("code").GetString());
        }

        using var viewerCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using (var viewerStream = await viewer.GetAsync(
                   "/api/operations/events/stream",
                   HttpCompletionOption.ResponseHeadersRead,
                   viewerCts.Token))
        {
            Assert.Equal(HttpStatusCode.OK, viewerStream.StatusCode);
        }

        viewerCts.Cancel();
        firstCts.Cancel();
        first.Dispose();

        HttpResponseMessage? reopened = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var attemptCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            HttpResponseMessage response;
            try
            {
                response = await owner.GetAsync(
                    "/api/operations/events/stream",
                    HttpCompletionOption.ResponseHeadersRead,
                    attemptCts.Token);
            }
            catch (OperationCanceledException)
            {
                await Task.Delay(200);
                continue;
            }

            if (response.StatusCode == HttpStatusCode.OK)
            {
                reopened = response;
                break;
            }

            response.Dispose();
            await Task.Delay(200);
        }

        Assert.NotNull(reopened);
        reopened!.Dispose();
    }

    [Fact]
    public async Task Network_host_returns_429_problem_and_keeps_health_open()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(
            data.Path,
            new HostRateLimitOptions
            {
                RequestsPerMinute = 2,
                ExpensiveRequestsPerMinute = 1,
                WindowSeconds = 60,
                AuditAfterRejections = 2,
            });
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/auth/me")).StatusCode);
        using var limited = await owner.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.StartsWith(
            "application/problem+json",
            limited.Content.Headers.ContentType?.ToString(),
            StringComparison.Ordinal);
        Assert.InRange(
            int.Parse(limited.Headers.GetValues("Retry-After").Single()),
            1,
            60);
        using var problem = JsonDocument.Parse(await limited.Content.ReadAsStringAsync());
        Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("rate_limited", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            "https://storyforge.local/problems/host-rate-limited",
            problem.RootElement.GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(
            problem.RootElement.GetProperty("traceId").GetString()));

        using var anonymous = Client(server);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var health = await anonymous.GetAsync("/api/health/ready/summary");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            using var openApi = await anonymous.GetAsync("/openapi.app.json");
            Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var batch = await SendJsonAsync(
                owner,
                HttpMethod.Post,
                "/api/batches",
                new
                {
                    projectId = "missing",
                    workflowId = "example-story",
                    version = "1.0.0",
                    items = new[] { new { inputs = new { } } },
                },
                csrf);
            if (attempt == 0)
            {
                Assert.NotEqual(HttpStatusCode.TooManyRequests, batch.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, batch.StatusCode);
            }
        }
    }

    [Fact]
    public async Task Authenticated_principals_are_isolated_and_anonymous_forwarded_headers_do_not_help()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(
            data.Path,
            new HostRateLimitOptions
            {
                RequestsPerMinute = 3,
                ExpensiveRequestsPerMinute = 2,
                WindowSeconds = 60,
                AuditAfterRejections = 2,
            });
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner);
        using var createUser = await SendJsonAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations/org_local/users",
            new
            {
                displayName = "Second user",
                loginName = "second",
                password = "second password 12345",
                roles = new[] { "viewer" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);

        using var second = Client(server);
        var (secondLogin, _) = await LoginAsync(second, "second", "second password 12345");
        Assert.Equal(HttpStatusCode.OK, secondLogin.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            (await owner.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/auth/me")).StatusCode);

        using var anonymous = Client(server);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/info")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/info")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/info")).StatusCode);
        using var forwarded = new HttpRequestMessage(HttpMethod.Get, "/api/workflows");
        forwarded.Headers.Add("X-Forwarded-For", "198.51.100.77");
        using var blocked = await anonymous.SendAsync(forwarded);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task Login_and_pairing_locks_survive_a_host_restart()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var options = new HostRateLimitOptions
        {
            RequestsPerMinute = 100,
            ExpensiveRequestsPerMinute = 100,
            WindowSeconds = 60,
        };

        await using (var first = await StartNetworkAsync(data.Path, options))
        {
            using var client = Client(first);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var failed = await client.PostAsJsonAsync(
                    "/api/auth/login",
                    new { name = "owner", password = "wrong-password" });
                Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
            }
        }

        await using (var second = await StartNetworkAsync(data.Path, options))
        {
            using var client = Client(second);
            var locked = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "wrong-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
            Assert.Contains(
                "Too many",
                await locked.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            for (var attempt = 0; attempt < 5; attempt++)
            {
                using var page = await client.GetAsync("/pair?code=wrong-code");
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            }

            using var lockedPairing = await client.GetAsync("/pair?code=wrong-code");
            Assert.Equal(HttpStatusCode.TooManyRequests, lockedPairing.StatusCode);
        }

        await using var third = await StartNetworkAsync(data.Path, options);
        using var restarted = Client(third);
        using var stillLocked = await restarted.GetAsync("/pair?code=wrong-code");
        Assert.Equal(HttpStatusCode.TooManyRequests, stillLocked.StatusCode);
    }

    private static HostRateLimitDecision Decide(
        HostApiRateLimiter limiter,
        string method,
        string path,
        AuthIdentity? identity,
        ref DateTimeOffset now)
    {
        var context = Context(method, path, "10.0.0.1");
        return limiter.Decide(context.Request, identity, now);
    }

    private static DefaultHttpContext Context(
        string method,
        string path,
        string remoteAddress)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
        return context;
    }

    private static AuthIdentity OwnerIdentity() => new(
        "owner",
        ["read", "run", "admin"],
        "owner",
        null,
        null,
        "user_owner",
        "Owner");

    private static WebCommandOptions NetworkOptions(
        string data,
        HostRateLimitOptions? rateLimit = null) => new()
    {
        Host = "127.0.0.1",
        Port = 0,
        Mode = SecurityMode.Network,
        DataDirectory = data,
        WorkflowsDirectory = RepositoryPath("workflows"),
        UiDirectory = Path.Combine(data, "no-ui"),
        RateLimit = rateLimit ?? new HostRateLimitOptions(),
    };

    private static async Task<WebServerHandle> StartNetworkAsync(
        string data,
        HostRateLimitOptions? rateLimit = null) =>
        await new WebCommand().StartAsync(
            NetworkOptions(data, rateLimit) with { CreateCertificate = true });

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name = "owner",
        string password = "correct horse battery")
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        var csrf = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = csrf.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object body,
        string csrf)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-rate-limit-test-" + Guid.NewGuid().ToString("N"));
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
                // Cleanup must not hide a failed test.
            }
        }
    }
}
