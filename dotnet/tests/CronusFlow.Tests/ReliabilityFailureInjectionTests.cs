using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using CronusFlow.App.Web;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Tests;

/// <summary>
/// Deterministic failure injection and restart recovery for the single-host
/// runtime boundary. Every test uses a temporary data directory, a loopback
/// host and a loopback runtime stub; no real provider or network is needed.
/// </summary>
public sealed class ReliabilityFailureInjectionTests
{
    private const string RuntimeToken = "reliability-runtime-secret-token-0123456789";
    private const string WorkflowId = "reliability-step";
    private const string WorkflowVersion = "1.0.0";

    public static IEnumerable<object[]> FailureModes()
    {
        yield return [RuntimeFailureMode.Http429];
        yield return [RuntimeFailureMode.Http500];
        yield return [RuntimeFailureMode.MalformedJson];
        yield return [RuntimeFailureMode.Timeout];
        yield return [RuntimeFailureMode.Unreachable];
    }

    [Theory]
    [MemberData(nameof(FailureModes))]
    public async Task Runtime_failure_fails_the_run_safely_and_a_retry_succeeds(
        RuntimeFailureMode mode)
    {
        await using var host = await ReliabilityHost.StartAsync(mode);
        var projectId = await host.CreateProjectAsync();
        var runId = await host.StartRunAsync(projectId);

        var failed = await host.WaitForTerminalAsync(runId);
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        var body = failed.GetRawText();
        var error = failed.GetProperty("error").GetString() ?? string.Empty;
        Assert.NotEqual(string.Empty, error);
        Assert.DoesNotContain(RuntimeToken, body, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, body, StringComparison.Ordinal);

        var expected = mode switch
        {
            RuntimeFailureMode.Http429 => "HTTP 429",
            RuntimeFailureMode.Http500 => "HTTP 500",
            RuntimeFailureMode.MalformedJson => "invalid JSON",
            RuntimeFailureMode.Timeout => "did not answer before the step timeout",
            RuntimeFailureMode.Unreachable => "cannot accept workflow",
            _ => throw new InvalidOperationException("Unknown failure mode."),
        };
        Assert.Contains(expected, error, StringComparison.OrdinalIgnoreCase);

        // The failure is recorded in the durable event log and the audit chain
        // still verifies. Neither carries the runtime credential or a host path.
        var events = await host.Client.GetStringAsync($"/api/runs/{runId}/events");
        Assert.Contains("\"run.failed\"", events, StringComparison.Ordinal);
        Assert.DoesNotContain(RuntimeToken, events, StringComparison.Ordinal);

        var audit = await host.Client.GetStringAsync(
            "/api/audit/events?eventType=run.started&limit=50");
        Assert.Contains(runId, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(RuntimeToken, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, audit, StringComparison.Ordinal);
        using (var integrity = JsonDocument.Parse(
                   await host.Client.GetStringAsync("/api/audit/integrity")))
        {
            Assert.True(integrity.RootElement.GetProperty("valid").GetBoolean());
        }

        // Host logs may carry the failure text, but never the bearer token.
        foreach (var logFile in Directory.EnumerateFiles(
                     Path.Combine(host.DataDirectory, "logs"),
                     "*",
                     SearchOption.AllDirectories))
        {
            using var stream = new FileStream(
                logFile,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = await reader.ReadToEndAsync();
            Assert.DoesNotContain(RuntimeToken, text, StringComparison.Ordinal);
        }

        // The runtime credential was actually sent to the stub, so the redaction
        // assertion above is not vacuous.
        if (mode != RuntimeFailureMode.Unreachable)
        {
            Assert.Equal("Bearer " + RuntimeToken, host.Runtime.ObservedAuthorization);
        }

        await host.Runtime.SetModeAsync(RuntimeFailureMode.Success);
        // Warm the newly started stub so the host's short compatibility probe
        // measures the failure path, not first-request JIT on this test process.
        using (var warm = new HttpClient
               {
                   BaseAddress = host.Runtime.BaseAddress,
                   Timeout = TimeSpan.FromSeconds(30),
               })
        {
            using var warmResponse = await warm.GetAsync("/v1/health");
            Assert.Equal(HttpStatusCode.OK, warmResponse.StatusCode);
        }

        // An unreachable runtime fails the compatibility check before any step
        // row exists, so that run retries from the start; the other modes retry
        // the failed draft step.
        var unreachable = mode == RuntimeFailureMode.Unreachable;
        using (var retry = await host.Client.PostAsync(
                   unreachable
                       ? $"/api/runs/{runId}/retry"
                       : $"/api/runs/{runId}/steps/draft/retry",
                   null))
        {
            var retryBody = await retry.Content.ReadAsStringAsync();
            Assert.True(
                retry.StatusCode == HttpStatusCode.OK,
                $"Retry returned {(int)retry.StatusCode}: {retryBody}");
        }

        var succeeded = await host.WaitForTerminalAsync(runId);
        Assert.True(
            succeeded.GetProperty("status").GetString() == "succeeded",
            succeeded.GetRawText());
        using (var steps = JsonDocument.Parse(
                   await host.Client.GetStringAsync($"/api/runs/{runId}/steps")))
        {
            var attempts = steps.RootElement.GetProperty("steps")
                .EnumerateArray()
                .ToArray();
            var expectedAttempt = unreachable ? 1 : 2;
            Assert.Contains(attempts, step =>
                step.GetProperty("stepId").GetString() == "draft"
                && step.GetProperty("status").GetString() == "succeeded"
                && step.GetProperty("attempt").GetInt32() == expectedAttempt);
        }
    }

    [Fact]
    public async Task Restart_and_expired_lease_takeover_resume_the_run_and_keep_state_intact()
    {
        await using var host = await ReliabilityHost.StartAsync(RuntimeFailureMode.Success);
        var projectId = await host.CreateProjectAsync();
        var operationId = await host.CreateOperationAsync();
        await host.DisposeHostOnlyAsync();

        // Simulate a host that stopped while it owned a run whose lease expired.
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var loaded = loader.Load(
            Path.Combine(host.WorkflowsDirectory, WorkflowId));
        Assert.True(loaded.IsValid, string.Join("; ", loaded.Diagnostics));
        var store = new WorkflowRunStore(Path.Combine(host.DataDirectory, "runs.db"));
        var service = new WorkflowRunService(store, loader, new UnusedRuntime());
        var runId = service.Start(
            loaded.Package!,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["brief"] = JsonNode.Parse("""{ "title": "Restart recovery" }"""),
            },
            projectId: projectId);
        store.Transition(runId, WorkflowRunStatuses.Running, null, "run.started");
        Assert.True(store.TryAcquireLease(
            runId,
            "crashed-host",
            DateTimeOffset.UtcNow.AddMinutes(-1)));

        await host.RestartHostAsync();

        // The restarted host sweeps interrupted runs as soon as it starts. If
        // it has not taken the run yet, ask for an explicit resume; a 409 means
        // this host already owns or finished it.
        JsonElement? resumed = null;
        var waitUntil = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < waitUntil && resumed is null)
        {
            using var response = await host.Client.GetAsync($"/api/runs/{runId}");
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());
            var status = document.RootElement.GetProperty("status").GetString();
            if (status is "succeeded" or "failed" or "cancelled")
            {
                resumed = document.RootElement.Clone();
            }
            else
            {
                await Task.Delay(50);
            }
        }

        if (resumed is null)
        {
            using var resume = await host.Client.PostAsync(
                $"/api/runs/{runId}/resume",
                null);
            var resumeBody = await resume.Content.ReadAsStringAsync();
            Assert.True(
                resume.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict,
                $"Resume returned {(int)resume.StatusCode}: {resumeBody}");
        }

        resumed ??= await host.WaitForTerminalAsync(runId);
        Assert.Equal("succeeded", resumed.Value.GetProperty("status").GetString());
        var events = await host.Client.GetStringAsync($"/api/runs/{runId}/events");
        Assert.Contains("\"run.succeeded\"", events, StringComparison.Ordinal);

        // Project and operations records created before the restart survived.
        using (var project = await host.Client.GetAsync($"/api/projects/{projectId}"))
        {
            Assert.Equal(HttpStatusCode.OK, project.StatusCode);
        }

        using (var operation = await host.Client.GetAsync(
                   $"/api/operations/{operationId}"))
        {
            Assert.Equal(HttpStatusCode.OK, operation.StatusCode);
        }

        // No database or audit chain was corrupted by the interrupted owner.
        foreach (var database in new[]
                 {
                     "runs.db",
                     "app.db",
                     "operations.db",
                     "audit.db",
                 })
        {
            var path = Path.Combine(host.DataDirectory, database);
            if (!File.Exists(path))
            {
                continue;
            }

            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            connection.Open();
            using var check = connection.CreateCommand();
            check.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", Convert.ToString(check.ExecuteScalar()));
        }

        using (var integrity = JsonDocument.Parse(
                   await host.Client.GetStringAsync("/api/audit/integrity")))
        {
            Assert.True(integrity.RootElement.GetProperty("valid").GetBoolean());
        }
    }

    public enum RuntimeFailureMode
    {
        Success,
        Http429,
        Http500,
        MalformedJson,
        Timeout,
        Unreachable,
    }

    private sealed class ReliabilityHost : IAsyncDisposable
    {
        private readonly string _root;
        private readonly string _ui;
        private WebServerHandle? _server;
        private HttpClient? _client;
        private bool _disposed;

        private ReliabilityHost(
            string root,
            string workflows,
            RuntimeStub runtime)
        {
            _root = root;
            WorkflowsDirectory = workflows;
            Runtime = runtime;
            _ui = Path.Combine(root, "no-ui");
            Directory.CreateDirectory(_ui);
        }

        public string Root => _root;

        public string DataDirectory => Path.Combine(_root, "data");

        public string WorkflowsDirectory { get; }

        public RuntimeStub Runtime { get; }

        public HttpClient Client =>
            _client ?? throw new InvalidOperationException("The host is not running.");

        public static async Task<ReliabilityHost> StartAsync(RuntimeFailureMode mode)
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                $"cronusflow-reliability-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var workflows = Path.Combine(root, "workflows");
            WriteWorkflowPackage(workflows);
            var runtime = mode == RuntimeFailureMode.Unreachable
                ? RuntimeStub.CreateUnreachable()
                : await RuntimeStub.StartAsync(mode);
            var host = new ReliabilityHost(root, workflows, runtime);
            try
            {
                await host.StartHostAsync();
                return host;
            }
            catch
            {
                await host.DisposeAsync();
                throw;
            }
        }

        public async Task<string> CreateProjectAsync()
        {
            using var response = await Client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Reliability project" });
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(
                response.StatusCode == HttpStatusCode.Created,
                $"Create project returned {(int)response.StatusCode}: {body}");
            using var document = JsonDocument.Parse(body);
            return document.RootElement.GetProperty("projectId").GetString()!;
        }

        public async Task<string> CreateOperationAsync()
        {
            using (var import = await SendAsync(
                       HttpMethod.Post,
                       "/api/operations/definition-samples/import",
                       new { sampleKey = "professional-services", version = "v1" },
                       "reliability-import"))
            {
                var body = await import.Content.ReadAsStringAsync();
                Assert.True(
                    import.StatusCode == HttpStatusCode.OK,
                    $"Import sample returned {(int)import.StatusCode}: {body}");
            }

            using var operation = await SendAsync(
                HttpMethod.Post,
                "/api/operations",
                new
                {
                    operationTypeKey = "engagement",
                    title = "Reliability engagement",
                    fields = new
                    {
                        engagement_summary = "Failure injection",
                        service_line = "advisory",
                    },
                },
                "reliability-operation");
            var operationBody = await operation.Content.ReadAsStringAsync();
            Assert.True(
                operation.StatusCode == HttpStatusCode.Created,
                $"Create operation returned {(int)operation.StatusCode}: {operationBody}");
            using var document = JsonDocument.Parse(operationBody);
            return document.RootElement.GetProperty("operationId").GetString()!;
        }

        public async Task<string> StartRunAsync(string projectId)
        {
            using var response = await Client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    projectId,
                    workflowId = WorkflowId,
                    version = WorkflowVersion,
                    inputs = new
                    {
                        brief = new { title = "Failure injection" },
                    },
                });
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(
                response.StatusCode == HttpStatusCode.Accepted,
                $"Start run returned {(int)response.StatusCode}: {body}");
            Assert.DoesNotContain(RuntimeToken, body, StringComparison.Ordinal);
            using var document = JsonDocument.Parse(body);
            return document.RootElement.GetProperty("runId").GetString()!;
        }

        public async Task<JsonElement> WaitForTerminalAsync(string runId)
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                using var response = await Client.GetAsync($"/api/runs/{runId}");
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync());
                var status = document.RootElement.GetProperty("status").GetString();
                if (status is "succeeded" or "failed" or "cancelled")
                {
                    return document.RootElement.Clone();
                }

                await Task.Delay(50);
            }

            throw new InvalidOperationException($"Run '{runId}' did not finish.");
        }

        public async Task DisposeHostOnlyAsync()
        {
            _client?.Dispose();
            _client = null;
            if (_server is not null)
            {
                await _server.DisposeAsync();
                _server = null;
            }
        }

        public async Task RestartHostAsync()
        {
            await DisposeHostOnlyAsync();
            await StartHostAsync();
        }

        private async Task StartHostAsync()
        {
            _server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Port = 0,
                WorkflowsDirectory = WorkflowsDirectory,
                DataDirectory = DataDirectory,
                UiDirectory = _ui,
                InferenceBaseAddress = Runtime.BaseAddress,
                BearerToken = RuntimeToken,
                InferenceTimeout = TimeSpan.FromSeconds(5),
                McpAutoStartBridge = false,
            });
            _client = _server.CreateClient();
            _client.Timeout = TimeSpan.FromSeconds(30);
        }

        private async Task<HttpResponseMessage> SendAsync(
            HttpMethod method,
            string path,
            object body,
            string idempotencyKey)
        {
            using var request = new HttpRequestMessage(method, path)
            {
                Content = JsonContent.Create(body),
            };
            request.Headers.Add("Idempotency-Key", idempotencyKey);
            return await Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await DisposeHostOnlyAsync();
            await Runtime.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class RuntimeStub : IAsyncDisposable
    {
        private readonly object _sync = new();
        private WebApplication? _app;
        private RuntimeFailureMode _mode;

        private RuntimeStub(int port, RuntimeFailureMode mode, bool started)
        {
            Port = port;
            _mode = mode;
            if (started)
            {
                throw new InvalidOperationException("Use StartAsync.");
            }
        }

        public int Port { get; }

        public Uri BaseAddress => new($"http://127.0.0.1:{Port}");

        public string? ObservedAuthorization { get; private set; }

        public static RuntimeStub CreateUnreachable()
        {
            var port = FreePort();
            return new RuntimeStub(port, RuntimeFailureMode.Unreachable, started: false);
        }

        public static async Task<RuntimeStub> StartAsync(RuntimeFailureMode mode)
        {
            var port = FreePort();
            var stub = new RuntimeStub(port, mode, started: false);
            await stub.StartAppAsync();
            return stub;
        }

        public async Task SetModeAsync(RuntimeFailureMode mode)
        {
            if (_app is null)
            {
                lock (_sync)
                {
                    _mode = mode;
                }

                await StartAppAsync();
                return;
            }

            lock (_sync)
            {
                _mode = mode;
            }
        }

        private async Task StartAppAsync()
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
            });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
            var app = builder.Build();
            app.MapGet(
                "/v1/health",
                () => Results.Text(
                    RuntimeStubServer.HealthyHealth,
                    "application/json"));
            app.MapPost(
                "/v1/workflow/steps/execute",
                async (HttpContext context) =>
                {
                    ObservedAuthorization =
                        context.Request.Headers.Authorization.ToString();
                    RuntimeFailureMode mode;
                    lock (_sync)
                    {
                        mode = _mode;
                    }

                    switch (mode)
                    {
                        case RuntimeFailureMode.Timeout:
                            try
                            {
                                await Task.Delay(
                                    TimeSpan.FromSeconds(10),
                                    context.RequestAborted);
                            }
                            catch (OperationCanceledException)
                            {
                            }

                            return Results.Empty;
                        case RuntimeFailureMode.Http429:
                            return Results.Content(
                                """{"error":{"message":"rate limited"}}""",
                                "application/json",
                                Encoding.UTF8,
                                429);
                        case RuntimeFailureMode.Http500:
                            return Results.Content(
                                """{"error":{"message":"runtime unavailable"}}""",
                                "application/json",
                                Encoding.UTF8,
                                500);
                        case RuntimeFailureMode.MalformedJson:
                            return Results.Text(
                                "this is not valid json",
                                "application/json");
                        case RuntimeFailureMode.Success:
                            return Results.Json(new
                            {
                                status = "succeeded",
                                outputs = new { text = "Reliability output" },
                            });
                        default:
                            return Results.StatusCode(503);
                    }
                });
            await app.StartAsync();
            _app = app;
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
                _app = null;
            }
        }

        private static int FreePort()
        {
            using var listener = new System.Net.Sockets.TcpListener(
                IPAddress.Loopback,
                0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    private sealed class UnusedRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("unused"),
                },
                []));
    }

    private static void WriteWorkflowPackage(string workflows)
    {
        var package = Path.Combine(workflows, WorkflowId);
        var models = Path.Combine(package, "models");
        Directory.CreateDirectory(models);
        File.WriteAllText(
            Path.Combine(package, "workflow.yaml"),
            $$$"""
            schema: storyforge.workflow/v2
            id: {{{WorkflowId}}}
            name: Reliability step
            version: {{{WorkflowVersion}}}
            description: Generates one text output for failure-injection tests.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
            """);
        File.WriteAllText(
            Path.Combine(models, "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: reliability-brief
            name: Reliability brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(models, "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: reliability-text
            name: Reliability text
            version: 1.0.0
            kind: text
            description: Generated text.
            """);
    }
}
