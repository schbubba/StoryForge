using System.Net;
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
                ? (200, """{"status":"ok"}""")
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
