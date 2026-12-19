using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Bundle health, auth log, runtime log and recent occurrence summary.</summary>
public sealed class DiagnosticsBundleRuntimeTests
{
    [Fact]
    public async Task Bundle_includes_auth_log_runtime_log_and_redacted_occurrence_summary()
    {
        using var data = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        store.InsertDiagnosticOccurrence(new ErrorOccurrence
        {
            Schema = DiagnosticContract.Schema,
            OccurrenceId = "occ_bundle_error",
            Timestamp = now,
            Severity = DiagnosticSeverity.Error,
            Code = "host.unhandled-exception",
            Category = DiagnosticCategory.Host,
            SourceBoundary = DiagnosticSourceBoundary.HostApi,
            Operation = "api.request",
            Message = "Authorization: Bearer bundle-secret-123",
            RunId = "run-bundle",
            TraceId = "trace-bundle",
            Fingerprint = "v1:" + new string('c', 32),
            FingerprintVersion = "v1",
        });
        await File.WriteAllTextAsync(
            Path.Combine(data.Path, "auth.log"),
            "login ok token=sf_abcdefghijklmnop\nAuthorization: Bearer auth-secret-456\n");
        var logs = Path.Combine(data.Path, "logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(
            Path.Combine(logs, "runtime-20261218.jsonl"),
            """{"time":"2026-12-18T10:00:00Z","level":"ERROR","message":"runtime failed key=sk-runtime-secret-123"}"""
            + "\n");
        await File.WriteAllTextAsync(
            Path.Combine(logs, "host-20261218.jsonl"),
            """{"time":"2026-12-18T10:00:00Z","level":"Info","message":"host started"}"""
            + "\n");
        await using var runtime = new RuntimeStubServer((path, _) =>
            path == "/v1/health"
                ? (200, RuntimeStubServer.HealthyHealth)
                : (404, "{}"));
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var created = await client.PostAsync("/api/settings/diagnostics", null);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var bundleId = dto.RootElement.GetProperty("bundleId").GetString();
        var path = Path.Combine(data.Path, "diagnostics", bundleId + ".json");
        var raw = await File.ReadAllTextAsync(path);
        using var bundle = JsonDocument.Parse(raw);
        var root = bundle.RootElement;

        Assert.Equal("ok (200)", root.GetProperty("runtime").GetProperty("state").GetString());
        var audit = root.GetProperty("auditLog");
        Assert.Equal("auth.log", audit.GetProperty("name").GetString());
        var auditText = audit.GetProperty("lines").ToString();
        Assert.Contains("login ok", auditText, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop", auditText, StringComparison.Ordinal);
        Assert.DoesNotContain("auth-secret-456", auditText, StringComparison.Ordinal);
        Assert.Contains("token=***", auditText, StringComparison.Ordinal);
        Assert.Contains("Bearer ***", auditText, StringComparison.Ordinal);

        var logNames = root.GetProperty("logs")
            .EnumerateArray()
            .Select(entry => entry.GetProperty("name").GetString()!)
            .ToArray();
        Assert.Contains("runtime-20261218.jsonl", logNames);
        Assert.Contains("host-20261218.jsonl", logNames);
        Assert.DoesNotContain("sk-runtime-secret-123", raw, StringComparison.Ordinal);

        var diagnostics = root.GetProperty("diagnostics");
        Assert.Equal(1, diagnostics.GetProperty("errorCount").GetInt32());
        Assert.Equal(0, diagnostics.GetProperty("warningCount").GetInt32());
        var recent = diagnostics.GetProperty("recent").EnumerateArray().ToArray();
        var occurrence = Assert.Single(recent);
        Assert.Equal("occ_bundle_error", occurrence.GetProperty("occurrenceId").GetString());
        Assert.Equal("run-bundle", occurrence.GetProperty("runId").GetString());
        Assert.DoesNotContain("bundle-secret-123", raw, StringComparison.Ordinal);
        Assert.Contains("Bearer ***", occurrence.GetProperty("message").GetString()!);
        Assert.True(
            diagnostics.GetProperty("fingerprints").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Bundle_includes_runtime_occurrences_in_merged_summary()
    {
        using var data = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var timestamp = now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'");
        var message = $"runtime failed with key=sk-runtime-secret-123 at {data.Path}";
        var messageJson = JsonSerializer.Serialize(message);
        await using var runtime = new RuntimeStubServer((path, _) =>
        {
            if (path == "/v1/health")
            {
                return (200, RuntimeStubServer.HealthyHealth);
            }

            if (path.StartsWith("/v1/admin/diagnostics/occurrence-ids", StringComparison.Ordinal))
            {
                return (200, """{"items":["occ_rt_bundle"],"total":1}""");
            }

            if (path.StartsWith("/v1/admin/diagnostics/fingerprints/query", StringComparison.Ordinal))
            {
                return (200, $$"""
                    {
                      "items": [{
                        "fingerprint": "v1:{{new string('d', 32)}}",
                        "fingerprint_version": "v1",
                        "code": "provider.unavailable",
                        "severity": "error",
                        "category": "provider",
                        "message": {{messageJson}},
                        "count": 1,
                        "first_seen_at": "{{timestamp}}",
                        "last_seen_at": "{{timestamp}}"
                      }]
                    }
                    """);
            }

            if (path.StartsWith("/v1/admin/diagnostics/occurrences", StringComparison.Ordinal))
            {
                if (path.Contains("severity=warning", StringComparison.Ordinal))
                {
                    return (200, """{"items":[],"total":0}""");
                }

                return (200, $$"""
                    {
                      "items": [{
                        "schema": "storyforge.diagnostic/v1",
                        "occurrence_id": "occ_rt_bundle",
                        "timestamp": "{{timestamp}}",
                        "severity": "error",
                        "code": "provider.unavailable",
                        "category": "provider",
                        "source_boundary": "inference.service",
                        "operation": "inference.chat",
                        "message": {{messageJson}},
                        "fingerprint": "v1:{{new string('d', 32)}}",
                        "fingerprint_version": "v1"
                      }],
                      "total": 1
                    }
                    """);
            }

            return (404, "{}");
        });
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var created = await client.PostAsync("/api/settings/diagnostics", null);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var path = Path.Combine(
            data.Path,
            "diagnostics",
            dto.RootElement.GetProperty("bundleId").GetString() + ".json");
        var raw = await File.ReadAllTextAsync(path);
        using var bundle = JsonDocument.Parse(raw);
        var diagnostics = bundle.RootElement.GetProperty("diagnostics");

        Assert.Equal(1, diagnostics.GetProperty("errorCount").GetInt32());
        Assert.Equal(0, diagnostics.GetProperty("warningCount").GetInt32());
        var recent = diagnostics.GetProperty("recent").EnumerateArray().ToArray();
        var occurrence = Assert.Single(recent);
        Assert.Equal("occ_rt_bundle", occurrence.GetProperty("occurrenceId").GetString());
        var fingerprint = Assert.Single(
            diagnostics.GetProperty("fingerprints").EnumerateArray());
        Assert.Equal(1, fingerprint.GetProperty("count").GetInt32());
        Assert.DoesNotContain("sk-runtime-secret-123", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(data.Path, raw, StringComparison.Ordinal);
        Assert.Contains("key=***", occurrence.GetProperty("message").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bundle_survives_missing_and_rotated_log_files()
    {
        using var data = new TempDirectory();
        await using var runtime = new RuntimeStubServer((_, _) => (404, "{}"));
        await using var server = await StartAsync(data.Path, runtime.BaseAddress);
        using var client = server.CreateClient();

        using var created = await client.PostAsync("/api/settings/diagnostics", null);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var path = Path.Combine(
            data.Path,
            "diagnostics",
            dto.RootElement.GetProperty("bundleId").GetString() + ".json");
        using var bundle = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var root = bundle.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("auditLog").ValueKind);
        Assert.Equal(
            0,
            root.GetProperty("diagnostics").GetProperty("errorCount").GetInt32());
        Assert.Equal(
            0,
            root.GetProperty("diagnostics").GetProperty("warningCount").GetInt32());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("logs").ValueKind);
        Assert.Equal(
            "reachable (404)",
            root.GetProperty("runtime").GetProperty("state").GetString());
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
                "storyforge-diagnostics-bundle-" + Guid.NewGuid().ToString("N"));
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
