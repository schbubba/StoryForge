using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StoryForge.App;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Diagnostics CLI occurrence queries and the shared healthy probe.</summary>
public sealed class HostDiagnosticsCommandTests
{
    [Fact]
    public async Task Diagnostics_reports_a_healthy_runtime_at_v1_health()
    {
        using var data = new TempDirectory();
        await using var runtime = new RuntimeStubServer((path, _) =>
            path == "/v1/health"
                ? (200, RuntimeStubServer.HealthyHealth)
                : (404, """{"error":"not found"}"""));
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with { Json = true },
            runtime.BaseAddress,
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output.ToString());
        Assert.Equal("ok (200)", document.RootElement.GetProperty("inference").GetString());
        Assert.Equal(
            JsonValueKind.Null,
            document.RootElement.GetProperty("inferenceDetail").ValueKind);
    }

    [Fact]
    public async Task Errors_queries_host_and_runtime_and_dedupes_with_host_winning()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        InsertOccurrence(
            store,
            "occ_host_one1",
            "host.unhandled-exception",
            DiagnosticSeverity.Error,
            now.AddMinutes(-10),
            "host older");
        InsertOccurrence(
            store,
            "occ_host_shared",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now.AddMinutes(-5),
            "host copy wins",
            providerId: "provider-a");
        await using var runtime = new RuntimeStubServer((path, _) =>
        {
            if (path.StartsWith("/v1/admin/diagnostics/occurrences", StringComparison.Ordinal))
            {
                var body = $$"""
                    {
                      "items": [
                        {{OccurrenceJson("occ_rt_new1", "provider.timeout", "warning", now.AddMinutes(-1), "runtime newer", "provider-a")}},
                        {{OccurrenceJson("occ_host_shared", "provider.timeout", "warning", now.AddMinutes(-2), "runtime duplicate", "provider-a")}},
                        {{OccurrenceJson("occ_rt_debug", "runtime.debug", "debug", now, "debug secret", null)}}
                      ],
                      "total": 2
                    }
                    """;
                return (200, body);
            }

            return (404, "{}");
        });
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with { Errors = true, Json = true },
            runtime.BaseAddress,
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output.ToString());
        var root = document.RootElement;
        Assert.False(root.GetProperty("runtimeUnavailable").GetBoolean());
        var items = root.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, items.Length);
        Assert.Equal("occ_rt_new1", items[0].GetProperty("occurrenceId").GetString());
        Assert.Equal("occ_host_shared", items[1].GetProperty("occurrenceId").GetString());
        Assert.Equal("host copy wins", items[1].GetProperty("message").GetString());
        Assert.Equal("occ_host_one1", items[2].GetProperty("occurrenceId").GetString());
        Assert.DoesNotContain(
            items,
            item => item.GetProperty("occurrenceId").GetString() == "occ_rt_debug");
        Assert.Equal(3, root.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Errors_filters_local_rows_and_marks_an_unreachable_runtime()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        InsertOccurrence(
            store,
            "occ_host_runa1",
            "workflow.step-failed",
            DiagnosticSeverity.Error,
            now.AddMinutes(-2),
            "run a failed",
            runId: "run-a",
            stepId: "draft",
            attempt: 1);
        InsertOccurrence(
            store,
            "occ_host_runb1",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now.AddMinutes(-1),
            "run b warning",
            runId: "run-b");
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with
            {
                Errors = true,
                Json = true,
                Severity = "error",
                RunId = "run-a",
            },
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output.ToString());
        var root = document.RootElement;
        Assert.True(root.GetProperty("runtimeUnavailable").GetBoolean());
        var item = Assert.Single(root.GetProperty("items").EnumerateArray());
        Assert.Equal("occ_host_runa1", item.GetProperty("occurrenceId").GetString());
        Assert.Equal("run-a", item.GetProperty("runId").GetString());
        Assert.Equal("draft", item.GetProperty("stepId").GetString());
        Assert.Equal(1, item.GetProperty("attempt").GetInt32());
    }

    [Fact]
    public async Task Errors_applies_documented_filters()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        var matching = DiagnosticFactory.CreateEvent(
                DiagnosticSeverity.Error,
                DiagnosticCategory.Provider,
                DiagnosticSourceBoundary.ProviderAdapter,
                "provider.call",
                "matching provider failure",
                code: "provider.timeout",
                occurrenceId: "occ_rt_match1",
                timestamp: now.AddMinutes(-5),
                workflowId: "wf-one",
                workflowVersion: "1.0.0",
                providerId: "provider-a",
                integrationId: "integration-a")
            .ToOccurrence();
        store.InsertDiagnosticOccurrence(matching);
        store.InsertDiagnosticOccurrence(
            DiagnosticFactory.CreateEvent(
                    DiagnosticSeverity.Error,
                    DiagnosticCategory.Provider,
                    DiagnosticSourceBoundary.ProviderAdapter,
                    "provider.call",
                    "too old provider failure",
                    code: "provider.timeout",
                    occurrenceId: "occ_rt_old1",
                    timestamp: now.AddHours(-2),
                    workflowId: "wf-two",
                    workflowVersion: "1.0.0",
                    providerId: "provider-b",
                    integrationId: "integration-b")
                .ToOccurrence());
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with
            {
                Errors = true,
                Json = true,
                Since = "1h",
                Category = "provider",
                Boundary = "provider.adapter",
                Workflow = "wf-one@1.0.0",
                ProviderId = "provider-a",
                IntegrationId = "integration-a",
                Fingerprint = matching.Fingerprint,
            },
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output.ToString());
        var item = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("occ_rt_match1", item.GetProperty("occurrenceId").GetString());
        Assert.Equal("provider-a", item.GetProperty("providerId").GetString());
        Assert.Equal("integration-a", item.GetProperty("integrationId").GetString());
        Assert.Equal("wf-one", item.GetProperty("workflowId").GetString());
        Assert.Equal("1.0.0", item.GetProperty("workflowVersion").GetString());
    }

    [Fact]
    public async Task Errors_text_output_is_compact_and_redacted()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        InsertOccurrence(
            store,
            "occ_host_secret1",
            "provider.authentication-failed",
            DiagnosticSeverity.Error,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            "Authorization: Bearer secret-cli-token",
            runId: "run-secret");
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with { Errors = true },
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        var text = output.ToString();
        Assert.Contains("provider.authentication-failed", text, StringComparison.Ordinal);
        Assert.Contains("run=run-secret", text, StringComparison.Ordinal);
        Assert.Contains("runtime: unavailable", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-cli-token", text, StringComparison.Ordinal);
        Assert.Contains("Bearer ***", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Errors_options_parse_filters_and_validate_values()
    {
        var options = DiagnosticsOptions.Parse(
            [
                "--errors",
                "--since", "24h",
                "--severity", "warning",
                "--workflow", "short-drama-episode@1.0.0",
                "--run", "run-1",
                "--step", "draft",
                "--provider", "openai",
                "--fingerprint", "v1:0123456789abcdef0123456789abcdef",
                "--limit", "10",
                "--json",
            ]);

        Assert.True(options.Errors);
        Assert.Equal("24h", options.Since);
        Assert.Equal("warning", options.Severity);
        Assert.Equal("short-drama-episode@1.0.0", options.Workflow);
        Assert.Equal("run-1", options.RunId);
        Assert.Equal("draft", options.StepId);
        Assert.Equal("openai", options.ProviderId);
        Assert.Equal(10, options.Limit);
        Assert.True(options.Json);
        Assert.Throws<ArgumentException>(
            () => DiagnosticsOptions.Parse(["--errors", "--severity", "debug"]));
        Assert.Throws<ArgumentException>(
            () => DiagnosticsOptions.Parse(["--errors", "--attempt", "-1"]));
    }

    private static DiagnosticsOptions Options(string dataDirectory) => new()
    {
        DataDirectory = dataDirectory,
        WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
    };

    private static void InsertOccurrence(
        WorkflowRunStore store,
        string occurrenceId,
        string code,
        DiagnosticSeverity severity,
        DateTimeOffset timestamp,
        string message,
        string? runId = null,
        string? stepId = null,
        int? attempt = null,
        string? providerId = null)
    {
        var category = code.StartsWith("provider.", StringComparison.Ordinal)
            ? DiagnosticCategory.Provider
            : DiagnosticCategory.Host;
        var boundary = category == DiagnosticCategory.Provider
            ? DiagnosticSourceBoundary.ProviderAdapter
            : DiagnosticSourceBoundary.HostApi;
        var diagnosticEvent = DiagnosticFactory.CreateEvent(
            severity,
            category,
            boundary,
            "test.operation",
            message,
            code: code,
            occurrenceId: occurrenceId,
            traceId: "trace-test-1",
            runId: runId,
            stepId: stepId,
            attempt: attempt,
            providerId: providerId,
            timestamp: timestamp);
        store.InsertDiagnosticOccurrence(diagnosticEvent.ToOccurrence());
    }

    private static string OccurrenceJson(
        string occurrenceId,
        string code,
        string severity,
        DateTimeOffset timestamp,
        string message,
        string? providerId)
    {
        var category = severity == "debug"
            ? "runtime"
            : "provider";
        var now = timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'");
        var fingerprint = "v1:" + new string('a', 32);
        var provider = providerId is null
            ? "null"
            : JsonSerializer.Serialize(providerId);
        return $$"""
            {
              "schema": "storyforge.diagnostic/v1",
              "occurrence_id": "{{occurrenceId}}",
              "timestamp": "{{now}}",
              "severity": "{{severity}}",
              "code": "{{code}}",
              "category": "{{category}}",
              "source_boundary": "provider.adapter",
              "operation": "provider.call",
              "message": "{{message}}",
              "provider_id": {{provider}},
              "fingerprint": "{{fingerprint}}",
              "fingerprint_version": "v1"
            }
            """;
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
                "storyforge-diagnostics-cli-" + Guid.NewGuid().ToString("N"));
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
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>A tiny loopback HTTP responder for runtime health and admin routes.</summary>
internal sealed class RuntimeStubServer : IAsyncDisposable
{
    public const string HealthyHealth = """
        {
          "status": "healthy",
          "version": "0.1.0",
          "contract_version": "1.0.0",
          "catalog_hash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
          "details": {
            "provider_count": 1,
            "workflow_step_contract_version": "1.1.0"
          }
        }
        """;

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _loop;
    private readonly Func<string, string?, (int Status, string Body)> _responder;
    private int _requestCount;

    public RuntimeStubServer(Func<string, string?, (int Status, string Body)> responder)
    {
        _responder = responder;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseAddress = new Uri($"http://127.0.0.1:{port}");
        _loop = Task.Run(LoopAsync);
    }

    public Uri BaseAddress { get; }

    public int RequestCount => Volatile.Read(ref _requestCount);

    private async Task LoopAsync()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener
                    .AcceptTcpClientAsync(_cancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException
                or ObjectDisposedException
                or SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(
                    stream,
                    Encoding.ASCII,
                    detectEncodingFromByteOrderMarks: false,
                    leaveOpen: true);
                var requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                {
                    return;
                }

                string? line;
                while (!string.IsNullOrEmpty(
                    line = await reader.ReadLineAsync().ConfigureAwait(false)))
                {
                }

                Interlocked.Increment(ref _requestCount);
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var target = parts.Length > 1 ? parts[1] : "/";
                var (status, body) = _responder(target, parts.Length > 0 ? parts[0] : null);
                var bytes = Encoding.UTF8.GetBytes(body);
                var reason = status switch
                {
                    200 => "OK",
                    400 => "Bad Request",
                    403 => "Forbidden",
                    404 => "Not Found",
                    _ => "Error",
                };
                var header = $"HTTP/1.1 {status} {reason}\r\n"
                    + "Content-Type: application/json\r\n"
                    + $"Content-Length: {bytes.Length}\r\n"
                    + "Connection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
                await stream.WriteAsync(bytes).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException
                or SocketException
                or ObjectDisposedException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        _listener.Stop();
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        _cancellation.Dispose();
    }
}
