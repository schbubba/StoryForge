using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Diagnostics;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Shared runtime health probe and local diagnostics health metrics.</summary>
public sealed class SystemHealthProbeTests
{
    [Fact]
    public async Task Host_readiness_is_ready_with_a_healthy_v1_health_runtime()
    {
        using var data = new TempDirectory();
        await using var runtime = new RuntimeStubServer((path, _) =>
            path == "/v1/health"
                ? (200, RuntimeStubServer.HealthyHealth)
                : (404, "{}"));
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var ready = await client.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using var document = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal("ready", root.GetProperty("status").GetString());
        var checks = root.GetProperty("checks").EnumerateArray().ToArray();
        var runtimeCheck = Assert.Single(
            checks,
            check => check.GetProperty("name").GetString() == "runtime");
        Assert.Equal("ok", runtimeCheck.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, runtimeCheck.GetProperty("detail").ValueKind);
        var diagnosticsCheck = Assert.Single(
            checks,
            check => check.GetProperty("name").GetString() == "diagnostics");
        Assert.Equal("ok", diagnosticsCheck.GetProperty("status").GetString());
        var detail = diagnosticsCheck.GetProperty("detail").GetString();
        Assert.Contains("recent errors: 0", detail, StringComparison.Ordinal);
        Assert.Contains("store write failures: 0", detail, StringComparison.Ordinal);
        Assert.Contains("cleanup: ok", detail, StringComparison.Ordinal);
        Assert.DoesNotContain(data.Path, detail, StringComparison.OrdinalIgnoreCase);

        using var summary = await client.GetAsync("/api/health/ready/summary");
        using var summaryJson = JsonDocument.Parse(
            await summary.Content.ReadAsStringAsync());
        Assert.Equal("ready", summaryJson.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Host_reports_an_older_runtime_without_a_step_contract_as_degraded()
    {
        using var data = new TempDirectory();
        await using var runtime = new RuntimeStubServer((path, _) =>
            path == "/v1/health"
                ? (200, """
                    {
                      "status": "healthy",
                      "version": "0.1.0",
                      "contract_version": "1.0.0",
                      "catalog_hash": "1111111111111111111111111111111111111111111111111111111111111111",
                      "details": { "provider_count": 2 }
                    }
                    """)
                : (404, "{}"));
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var ready = await client.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using var document = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());
        var runtimeCheck = document.RootElement
            .GetProperty("checks")
            .EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "runtime");
        Assert.Equal("degraded", runtimeCheck.GetProperty("status").GetString());
        var detail = runtimeCheck.GetProperty("detail").GetString()!;
        Assert.Contains("workflow step contract", detail, StringComparison.Ordinal);
        Assert.Contains("1.1.0", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_reports_an_explicitly_older_step_contract_as_degraded()
    {
        using var data = new TempDirectory();
        await using var runtime = new RuntimeStubServer((path, _) =>
            path == "/v1/health"
                ? (200, """
                    {
                      "status": "healthy",
                      "version": "0.1.0",
                      "contract_version": "1.0.0",
                      "catalog_hash": "2222222222222222222222222222222222222222222222222222222222222222",
                      "details": { "workflow_step_contract_version": "1.0.0" }
                    }
                    """)
                : (404, "{}"));
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var ready = await client.GetAsync("/api/health/ready");
        using var document = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());
        var runtimeCheck = document.RootElement
            .GetProperty("checks")
            .EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "runtime");
        Assert.Equal("degraded", runtimeCheck.GetProperty("status").GetString());
        var detail = runtimeCheck.GetProperty("detail").GetString()!;
        Assert.Contains("1.0.0", detail, StringComparison.Ordinal);
        Assert.Contains("1.1.0", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_rejects_a_run_before_dispatch_when_the_runtime_step_contract_is_older()
    {
        using var data = new TempDirectory();
        var executeCalls = 0;
        await using var runtime = new RuntimeStubServer((path, _) =>
        {
            if (path == "/v1/health")
            {
                return (503, """
                    {
                      "status": "unhealthy",
                      "version": "0.1.0",
                      "contract_version": "1.0.0",
                      "catalog_hash": "3333333333333333333333333333333333333333333333333333333333333333",
                      "details": { "workflow_step_contract_version": "1.0.0" }
                    }
                    """);
            }

            if (path.StartsWith("/v1/workflow/steps/execute", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref executeCalls);
                return (422, """{"error":"invalid_request","detail":[{"type":"extra_forbidden"}]}""");
            }

            return (404, "{}");
        });
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var ready = await client.GetAsync("/api/health/ready");
        using var readyJson = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        Assert.Equal("degraded", readyJson.RootElement.GetProperty("status").GetString());
        var runtimeCheck = readyJson.RootElement
            .GetProperty("checks")
            .EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "runtime");
        var readinessDetail = runtimeCheck.GetProperty("detail").GetString()!;
        Assert.Contains("1.1.0", readinessDetail, StringComparison.Ordinal);
        Assert.Contains("1.0.0", readinessDetail, StringComparison.Ordinal);

        using var projectResponse = await client.PostAsJsonAsync(
            "/api/projects",
            new { name = "Compatibility" });
        projectResponse.EnsureSuccessStatusCode();
        using var projectJson = JsonDocument.Parse(
            await projectResponse.Content.ReadAsStringAsync());
        var projectId = projectJson.RootElement.GetProperty("projectId").GetString()!;

        using var start = await client.PostAsJsonAsync(
            "/api/runs",
            new
            {
                projectId,
                workflowId = "example-story",
                version = "1.0.0",
                inputs = new
                {
                    request = new { title = "Compatibility", premise = "Check the runtime contract." },
                },
            });
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        using var startJson = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var runId = startJson.RootElement.GetProperty("runId").GetString()!;

        using var detail = await WaitForRunAsync(client, runId);
        Assert.Equal("failed", detail.RootElement.GetProperty("status").GetString());
        var error = detail.RootElement.GetProperty("error").GetString()!;
        Assert.Contains("cannot accept workflow steps", error, StringComparison.Ordinal);
        Assert.Contains("1.1.0", error, StringComparison.Ordinal);
        Assert.Contains("1.0.0", error, StringComparison.Ordinal);
        Assert.Equal(0, Volatile.Read(ref executeCalls));
    }

    [Fact]
    public async Task Host_reports_a_runtime_health_route_failure_as_degraded()
    {
        using var data = new TempDirectory();
        await using var runtime = new RuntimeStubServer((_, _) => (503, "{}"));
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var ready = await client.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using var document = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());
        var runtimeCheck = document.RootElement
            .GetProperty("checks")
            .EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "runtime");
        Assert.Equal("degraded", runtimeCheck.GetProperty("status").GetString());
        Assert.Contains(
            "503",
            runtimeCheck.GetProperty("detail").GetString()!,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Diagnostics_health_reports_counts_sizes_and_degraded_states()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var health = new DiagnosticsHealth(data.Path);
        var initial = health.Snapshot(store);
        Assert.Equal("ok", initial.Status);
        Assert.Equal(0, initial.RecentErrorCount);
        Assert.Equal(0, initial.StoreWriteFailureCount);
        Assert.Equal(0, initial.LogDirectoryBytes);
        Assert.Equal("not-run", initial.CleanupStatus);

        var logs = Path.Combine(data.Path, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "host-20261218.jsonl"), new string('x', 128));
        var diagnosticEvent = DiagnosticFactory.CreateEvent(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Host,
            DiagnosticSourceBoundary.HostApi,
            "api.request",
            "recent error",
            code: "host.unhandled-exception");
        store.InsertDiagnosticOccurrence(diagnosticEvent.ToOccurrence());
        var withError = health.Snapshot(store);
        Assert.Equal("ok", withError.Status);
        Assert.Equal(1, withError.RecentErrorCount);
        Assert.Equal(128, withError.LogDirectoryBytes);

        store.InsertDiagnosticOccurrence(null!);
        var withWriteFailure = health.Snapshot(store);
        Assert.Equal("degraded", withWriteFailure.Status);
        Assert.Equal(1, withWriteFailure.StoreWriteFailureCount);
        Assert.Equal("an occurrence write failed", withWriteFailure.Detail);

        health.RecordCleanup(3, failed: true);
        var withCleanupFailure = health.Snapshot(store);
        Assert.Equal("degraded", withCleanupFailure.Status);
        Assert.Equal("failed", withCleanupFailure.CleanupStatus);
        Assert.Equal(3, withCleanupFailure.LastCleanupDeleted);
        Assert.NotNull(withCleanupFailure.LastCleanupAt);
    }

    private static async Task<JsonDocument> WaitForRunAsync(
        HttpClient client,
        string runId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync($"/api/runs/{runId}");
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var status = document.RootElement.GetProperty("status").GetString();
            if (status is "succeeded" or "failed" or "cancelled")
            {
                return JsonDocument.Parse(body);
            }

            await Task.Delay(50);
        }

        throw new InvalidOperationException($"Run '{runId}' did not finish.");
    }

    private static async Task<WebServerHandle> StartAsync(string data, Uri runtimeBase)
    {
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        await File.WriteAllTextAsync(
            Path.Combine(ui, "index.html"),
            "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
            DataDirectory = data,
            UiDirectory = ui,
            InferenceBaseAddress = runtimeBase,
        });
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-system-health-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
