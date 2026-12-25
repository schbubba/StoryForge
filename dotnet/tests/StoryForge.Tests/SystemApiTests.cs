using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.SystemApi;

namespace StoryForge.Tests;

/// <summary>Health, info, request id and idempotency over the real host.</summary>
public sealed class SystemApiTests
{
    [Fact]
    public async Task Host_reports_health_and_info()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var health = await client.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            using var healthJson = JsonDocument.Parse(
                await health.Content.ReadAsStringAsync());
            Assert.Equal("ok", healthJson.RootElement.GetProperty("status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                healthJson.RootElement.GetProperty("version").GetString()));

            using var info = await client.GetAsync("/api/info");
            Assert.Equal(HttpStatusCode.OK, info.StatusCode);
            using var infoJson = JsonDocument.Parse(await info.Content.ReadAsStringAsync());
            Assert.Equal("StoryForge", infoJson.RootElement.GetProperty("product").GetString());
            Assert.Equal("local", infoJson.RootElement.GetProperty("securityMode").GetString());
            Assert.True(infoJson.RootElement.GetProperty("capabilities").GetArrayLength() > 0);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_readiness_checks()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var ready = await client.GetAsync("/api/health/ready");
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            using var document = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
            var checks = document.RootElement
                .GetProperty("checks")
                .EnumerateArray()
                .ToArray();

            Assert.Contains(
                checks,
                check => check.GetProperty("name").GetString() == "host"
                    && check.GetProperty("status").GetString() == "ok");
            Assert.Contains(checks, check => check.GetProperty("name").GetString() == "database");
            Assert.Contains(checks, check => check.GetProperty("name").GetString() == "catalogs");
            Assert.Contains(checks, check => check.GetProperty("name").GetString() == "runtime");

            // No runtime listens in the test, so the host is degraded, not ready.
            Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_public_readiness_summary_without_details()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/health/ready/summary");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(raw);
            var property = Assert.Single(document.RootElement.EnumerateObject());
            Assert.Equal("status", property.Name);
            Assert.Equal("degraded", property.Value.GetString());
            Assert.DoesNotContain("checks", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(data, raw, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Public_readiness_summary_caches_the_check_result()
    {
        var data = TemporaryDirectory();
        try
        {
            var time = new MutableTimeProvider();
            using var service = new SystemService(
                data,
                WorkflowsDirectory(),
                new Uri("http://127.0.0.1:1"),
                null,
                SecurityMode.LocalOwner,
                time);

            var first = await service.ReadySummaryAsync();
            var second = await service.ReadySummaryAsync();
            Assert.Same(first, second);

            time.Advance(TimeSpan.FromSeconds(6));
            var third = await service.ReadySummaryAsync();
            Assert.NotSame(first, third);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task A_cancelled_first_summary_caller_still_populates_the_cache()
    {
        var data = TemporaryDirectory();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var responderStop = new CancellationTokenSource();
        var requests = 0;
        var responder = Task.Run(async () =>
        {
            try
            {
                while (!responderStop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(responderStop.Token);
                    Interlocked.Increment(ref requests);
                    accepted.TrySetResult(true);
                    var stream = client.GetStream();
                    var buffer = new byte[1024];
                    await stream.ReadAsync(buffer, responderStop.Token);
                    await release.Task.WaitAsync(responderStop.Token);
                    var response = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray();
                    await stream.WriteAsync(response, responderStop.Token);
                    await stream.FlushAsync(responderStop.Token);
                }
            }
            catch (Exception exception) when (
                exception is ObjectDisposedException
                    or SocketException
                    or OperationCanceledException
                    || (exception is InvalidOperationException
                        && responderStop.IsCancellationRequested))
            {
                // The listener stops when the test finishes.
            }
        });

        try
        {
            var time = new MutableTimeProvider();
            using var service = new SystemService(
                data,
                WorkflowsDirectory(),
                new Uri($"http://127.0.0.1:{port}"),
                null,
                SecurityMode.LocalOwner,
                time);
            using var cancellation = new CancellationTokenSource();

            var first = service.ReadySummaryAsync(cancellation.Token);
            await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            release.TrySetResult(true);

            var firstResult = await first;
            var secondResult = await service.ReadySummaryAsync();
            Assert.Same(firstResult, secondResult);
            Assert.Equal(1, Volatile.Read(ref requests));
        }
        finally
        {
            responderStop.Cancel();
            listener.Stop();
            await responder.WaitAsync(TimeSpan.FromSeconds(5));
            Delete(data);
        }
    }

    [Fact]
    public async Task Every_response_carries_a_request_id()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var generated = await client.GetAsync("/api/health");
            var generatedId = Assert.Single(generated.Headers.GetValues("X-Request-Id"));
            Assert.Equal(32, generatedId.Length);

            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
            request.Headers.Add("X-Request-Id", "client-request-1");
            using var echoed = await client.SendAsync(request);
            Assert.Equal(
                "client-request-1",
                Assert.Single(echoed.Headers.GetValues("X-Request-Id")));

            using var bad = new HttpRequestMessage(HttpMethod.Get, "/api/health");
            bad.Headers.Add("X-Request-Id", "bad id with spaces");
            using var replaced = await client.SendAsync(bad);
            Assert.NotEqual(
                "bad id with spaces",
                Assert.Single(replaced.Headers.GetValues("X-Request-Id")));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task A_repeated_start_with_the_same_key_returns_one_run()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Idempotent starts" });
            using var createdJson = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var projectId = createdJson.RootElement.GetProperty("projectId").GetString();
            var start = JsonSerializer.Serialize(new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId,
                inputs = new { brief = new { title = "One" }, context = new { } },
            });
            var other = JsonSerializer.Serialize(new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId,
                inputs = new { brief = new { title = "Two" }, context = new { } },
            });

            using var first = await StartAsync(client, start, "start-key-1");
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
            var runId = firstJson.RootElement.GetProperty("runId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(runId));

            using var second = await StartAsync(client, start, "start-key-1");
            Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
            using var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
            Assert.Equal(runId, secondJson.RootElement.GetProperty("runId").GetString());
            Assert.Equal(
                "true",
                Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));

            using var different = await StartAsync(client, other, "start-key-1");
            Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);

            var runs = await client.GetStringAsync("/api/runs");
            using var runsJson = JsonDocument.Parse(runs);
            Assert.Single(runsJson.RootElement.EnumerateArray());

            var filtered = await client.GetStringAsync(
                "/api/runs?workflowId=short-drama-episode&workflowVersion=1.0.0");
            using var filteredJson = JsonDocument.Parse(filtered);
            Assert.Single(filteredJson.RootElement.EnumerateArray());

            var otherRuns = await client.GetStringAsync(
                "/api/runs?workflowId=other-workflow&workflowVersion=1.0.0");
            using var otherJson = JsonDocument.Parse(otherRuns);
            Assert.Empty(otherJson.RootElement.EnumerateArray());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Two_parallel_starts_with_one_key_create_one_run()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Parallel starts" });
            using var createdJson = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var projectId = createdJson.RootElement.GetProperty("projectId").GetString();
            var body = JsonSerializer.Serialize(new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId,
                inputs = new { brief = new { title = "One" }, context = new { } },
            });

            var first = StartAsync(client, body, "parallel-key");
            var second = StartAsync(client, body, "parallel-key");
            var responses = await Task.WhenAll(first, second);
            try
            {
                Assert.All(
                    responses,
                    response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            var runs = await client.GetStringAsync("/api/runs");
            using var runsJson = JsonDocument.Parse(runs);
            Assert.Single(runsJson.RootElement.EnumerateArray());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task A_failed_start_before_a_run_can_retry()
    {
        var store = new IdempotencyStore();
        var calls = 0;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        SystemEndpoints.UseIdempotency(app, store);
        app.MapPost(
            "/api/runs",
            () =>
            {
                calls += 1;
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            });
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var first = await StartAsync(client, "{}", "failed-key");
        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);

        using var second = await StartAsync(client, "{}", "failed-key");
        Assert.Equal(HttpStatusCode.InternalServerError, second.StatusCode);
        Assert.False(second.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_failed_start_after_a_run_is_replayed()
    {
        var store = new IdempotencyStore();
        var calls = 0;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        SystemEndpoints.UseIdempotency(app, store);
        app.MapPost(
            "/api/runs",
            (HttpContext context) =>
            {
                calls += 1;
                context.Items[SystemEndpoints.RunCreatedItem] = true;
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            });
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var first = await StartAsync(client, "{}", "failed-key");
        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);

        using var second = await StartAsync(client, "{}", "failed-key");
        Assert.Equal(HttpStatusCode.InternalServerError, second.StatusCode);
        Assert.Equal(
            "true",
            Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_repeated_project_create_with_the_same_key_returns_one_project()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var body = JsonSerializer.Serialize(new { name = "Idempotent projects" });
            var other = JsonSerializer.Serialize(new { name = "Different project" });

            using var first = await PostJsonAsync(
                client,
                "/api/projects",
                body,
                "project-key-1");
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
            var projectId = firstJson.RootElement.GetProperty("projectId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(projectId));

            using var second = await PostJsonAsync(
                client,
                "/api/projects",
                body,
                "project-key-1");
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            using var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
            Assert.Equal(
                projectId,
                secondJson.RootElement.GetProperty("projectId").GetString());
            Assert.Equal(
                "true",
                Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));

            using var different = await PostJsonAsync(
                client,
                "/api/projects",
                other,
                "project-key-1");
            Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);

            var projects = await client.GetStringAsync("/api/projects");
            using var projectsJson = JsonDocument.Parse(projects);
            Assert.Single(projectsJson.RootElement.EnumerateArray());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Two_parallel_project_creates_with_one_key_create_one_project()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var body = JsonSerializer.Serialize(new { name = "Parallel projects" });

            var first = PostJsonAsync(client, "/api/projects", body, "parallel-project-key");
            var second = PostJsonAsync(client, "/api/projects", body, "parallel-project-key");
            var responses = await Task.WhenAll(first, second);
            try
            {
                Assert.All(
                    responses,
                    response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            var projects = await client.GetStringAsync("/api/projects");
            using var projectsJson = JsonDocument.Parse(projects);
            Assert.Single(projectsJson.RootElement.EnumerateArray());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task An_expired_project_key_runs_the_request_again()
    {
        var time = new MutableTimeProvider();
        var store = new IdempotencyStore(time);
        var calls = 0;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        SystemEndpoints.UseIdempotency(app, store);
        app.MapPost(
            "/api/projects",
            () =>
            {
                calls += 1;
                return Results.Created("/api/projects/p", new { projectId = $"p{calls}" });
            });
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var first = await PostJsonAsync(client, "/api/projects", "{}", "expiring-key");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        time.Advance(TimeSpan.FromHours(25));
        using var second = await PostJsonAsync(client, "/api/projects", "{}", "expiring-key");
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.False(second.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_key_holds_one_caller_at_a_time()
    {
        var store = new IdempotencyStore();
        var first = await store.LockAsync("key", CancellationToken.None);
        var second = store.LockAsync("key", CancellationToken.None);

        Assert.False(second.IsCompleted);
        first.Dispose();
        using var gate = await second;
        Assert.True(second.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_key_expires_after_24_hours()
    {
        var time = new MutableTimeProvider();
        var store = new IdempotencyStore(time);
        store.Store("key", "fingerprint", 202, "application/json", null, [1]);

        Assert.True(store.TryGet("key", out _));
        time.Advance(TimeSpan.FromHours(23));
        Assert.True(store.TryGet("key", out _));
        time.Advance(TimeSpan.FromHours(2));
        Assert.False(store.TryGet("key", out _));
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    private static Task<HttpResponseMessage> StartAsync(
        HttpClient client,
        string json,
        string key) =>
        PostJsonAsync(client, "/api/runs", json, key);

    private static async Task<HttpResponseMessage> PostJsonAsync(
        HttpClient client,
        string path,
        string json,
        string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        // Serve a UI build, as the shipped host does, so an unmatched API path
        // takes the same fallback route here as in production.
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(ui, "index.html"), "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
            DataDirectory = data,
            UiDirectory = ui,
            // Nothing listens on port 1, so the runtime check is always
            // degraded and the readiness test does not depend on the machine.
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });
    }

    private static string WorkflowsDirectory() => TestWorkflowPackages.AllDirectory;

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-system-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
