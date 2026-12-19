using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Workflows;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Read-only diagnostic routes, merged queries and structured runtime transport.</summary>
public sealed class HostDiagnosticsApiTests
{
    [Fact]
    public async Task Host_lists_filters_and_reads_redacted_local_occurrences()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        InsertOccurrence(
            store,
            "occ_host_error",
            "host.unhandled-exception",
            DiagnosticSeverity.Error,
            now.AddMinutes(-2),
            "run a failed",
            runId: "run-a",
            stepId: "draft",
            attempt: 1);
        InsertOccurrence(
            store,
            "occ_host_warning",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now.AddMinutes(-1),
            "run b warning",
            runId: "run-b");
        store.InsertDiagnosticOccurrence(new ErrorOccurrence
        {
            Schema = DiagnosticContract.Schema,
            OccurrenceId = "occ_host_redact",
            Timestamp = now,
            Severity = DiagnosticSeverity.Error,
            Code = "host.unhandled-exception",
            Category = DiagnosticCategory.Host,
            SourceBoundary = DiagnosticSourceBoundary.HostApi,
            Operation = "api.request",
            Message = "Authorization: Bearer api-secret-123",
            Fingerprint = "v1:" + new string('b', 32),
            FingerprintVersion = "v1",
        });
        await using var server = await StartAsync(data.Path, new Uri("http://127.0.0.1:1"));
        using var client = server.CreateClient();

        using var filtered = await client.GetAsync(
            "/api/diagnostics/occurrences?run=run-a");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        using var filteredJson = JsonDocument.Parse(
            await filtered.Content.ReadAsStringAsync());
        var filteredRoot = filteredJson.RootElement;
        Assert.True(filteredRoot.GetProperty("runtimeUnavailable").GetBoolean());
        var filteredItem = Assert.Single(filteredRoot.GetProperty("items").EnumerateArray());
        Assert.Equal("occ_host_error", filteredItem.GetProperty("occurrenceId").GetString());
        Assert.Equal("run-a", filteredItem.GetProperty("runId").GetString());
        Assert.Equal("draft", filteredItem.GetProperty("stepId").GetString());
        Assert.Equal(1, filteredItem.GetProperty("attempt").GetInt32());

        using var detail = await client.GetAsync("/api/diagnostics/occurrences/occ_host_redact");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var detailBody = await detail.Content.ReadAsStringAsync();
        using var detailJson = JsonDocument.Parse(detailBody);
        Assert.Equal(
            "occ_host_redact",
            detailJson.RootElement.GetProperty("occurrenceId").GetString());
        Assert.DoesNotContain("api-secret-123", detailBody, StringComparison.Ordinal);
        Assert.Contains("Bearer ***", detailBody, StringComparison.Ordinal);

        using var missing = await client.GetAsync("/api/diagnostics/occurrences/occ_missing");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var missingJson = JsonDocument.Parse(
            await missing.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(
            missingJson.RootElement.GetProperty("traceId").GetString()));

        using var fingerprints = await client.GetAsync("/api/diagnostics/fingerprints");
        Assert.Equal(HttpStatusCode.OK, fingerprints.StatusCode);
        using var fingerprintJson = JsonDocument.Parse(
            await fingerprints.Content.ReadAsStringAsync());
        Assert.True(
            fingerprintJson.RootElement.GetProperty("items").GetArrayLength() > 0);
        Assert.DoesNotContain(
            "api-secret-123",
            fingerprintJson.RootElement.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_fingerprint_summary_uses_runtime_aggregate_and_excludes_shared_ids()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        InsertOccurrence(
            store,
            "occ_host_shared",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now,
            "host shared");
        string? fingerprintBody = null;
        var occurrenceListCalls = 0;
        var handler = new StaticHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/admin/diagnostics/occurrence-ids")
            {
                return Json(
                    HttpStatusCode.OK,
                    """{"items":["occ_host_shared","occ_rt_shared"],"total":2}""");
            }

            if (path == "/v1/admin/diagnostics/fingerprints/query")
            {
                fingerprintBody = await request.Content!.ReadAsStringAsync();
                return Json(HttpStatusCode.OK, $$"""
                    {
                      "items": [{
                        "fingerprint": "v1:{{new string('a', 32)}}",
                        "fingerprint_version": "v1",
                        "code": "provider.timeout",
                        "severity": "warning",
                        "category": "provider",
                        "message": "runtime group",
                        "count": 104,
                        "first_seen_at": "2026-12-18T00:00:00Z",
                        "last_seen_at": "2026-12-18T01:00:00Z"
                      }]
                    }
                    """);
            }

            if (path == "/v1/admin/diagnostics/occurrences")
            {
                occurrenceListCalls++;
            }

            return Json(HttpStatusCode.NotFound, "{}");
        });
        await using var server = await StartAsync(
            data.Path,
            new Uri("http://runtime.test"),
            new HttpClient(handler));
        using var client = server.CreateClient();

        using var response = await client.GetAsync("/api/diagnostics/fingerprints");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var runtimeGroup = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("fingerprint").GetString()
                == "v1:" + new string('a', 32));
        Assert.Equal(104, runtimeGroup.GetProperty("count").GetInt32());
        Assert.Equal(0, occurrenceListCalls);
        Assert.NotNull(fingerprintBody);
        Assert.Contains("occ_host_shared", fingerprintBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("occ_rt_shared", fingerprintBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_occurrence_paging_is_not_capped_at_ten_thousand_rows()
    {
        using var data = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var handler = new StaticHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/admin/diagnostics/occurrence-ids")
            {
                return Json(HttpStatusCode.OK, """{"items":[],"total":0}""");
            }

            if (path != "/v1/admin/diagnostics/occurrences")
            {
                return Json(HttpStatusCode.NotFound, "{}");
            }

            var query = request.RequestUri.Query.TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .ToDictionary(
                    pair => pair[0],
                    pair => pair.Length > 1 ? pair[1] : string.Empty,
                    StringComparer.Ordinal);
            var limit = int.Parse(query["limit"], System.Globalization.CultureInfo.InvariantCulture);
            var offset = int.Parse(query["offset"], System.Globalization.CultureInfo.InvariantCulture);
            var items = Enumerable.Range(offset, Math.Min(limit, 20_000 - offset))
                .Select(index => OccurrenceJson(
                    $"occ_rt_{index:000000}",
                    "provider.timeout",
                    "warning",
                    now.AddSeconds(-index),
                    "runtime row",
                    null));
            return Json(HttpStatusCode.OK, $$"""
                {"items":[{{string.Join(",", items)}}],"total":20000}
                """);
        });
        await using var server = await StartAsync(
            data.Path,
            new Uri("http://runtime.test"),
            new HttpClient(handler));
        using var client = server.CreateClient();

        using var response = await client.GetAsync(
            "/api/diagnostics/occurrences?limit=2&offset=10050");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(20_000, root.GetProperty("total").GetInt32());
        var ids = root.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("occurrenceId").GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(new[] { "occ_rt_010050", "occ_rt_010051" }, ids);
    }

    [Fact]
    public async Task Host_merges_runtime_occurrences_and_excludes_debug_records()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        InsertOccurrence(
            store,
            "occ_host_shared",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now.AddMinutes(-5),
            "host copy",
            providerId: "provider-a");
        var handler = new StaticHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/admin/diagnostics/occurrences")
            {
                return Json(HttpStatusCode.OK, $$"""
                    {
                      "items": [
                        {{OccurrenceJson("occ_rt_new1", "provider.timeout", "warning", now.AddMinutes(-1), "runtime newer", "provider-a")}},
                        {{OccurrenceJson("occ_host_shared", "provider.timeout", "warning", now.AddMinutes(-2), "runtime duplicate", "provider-a")}},
                        {{OccurrenceJson("occ_rt_debug", "runtime.debug", "debug", now, "debug text", null)}}
                      ],
                      "total": 2
                    }
                    """);
            }

            return Json(HttpStatusCode.NotFound, "{}");
        });
        await using var server = await StartAsync(
            data.Path,
            new Uri("http://runtime.test"),
            new HttpClient(handler));
        using var client = server.CreateClient();

        using var response = await client.GetAsync("/api/diagnostics/occurrences");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.False(root.GetProperty("runtimeUnavailable").GetBoolean());
        var items = root.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal("occ_rt_new1", items[0].GetProperty("occurrenceId").GetString());
        Assert.Equal("occ_host_shared", items[1].GetProperty("occurrenceId").GetString());
        Assert.Equal("host copy", items[1].GetProperty("message").GetString());
        Assert.DoesNotContain(
            items,
            item => item.GetProperty("occurrenceId").GetString() == "occ_rt_debug");
    }

    [Fact]
    public async Task Host_merges_runtime_before_applying_page_and_forwards_filters()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var now = DateTimeOffset.UtcNow;
        InsertOccurrence(
            store,
            "occ_host_old1",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now.AddMinutes(-4),
            "host old",
            attempt: 1,
            projectId: "p1",
            connectionId: "c1");
        InsertOccurrence(
            store,
            "occ_host_mid1",
            "provider.timeout",
            DiagnosticSeverity.Warning,
            now.AddMinutes(-2),
            "host mid",
            attempt: 1,
            projectId: "p1",
            connectionId: "c1");
        Uri? captured = null;
        var handler = new StaticHandler(request =>
        {
            captured = request.RequestUri;
            return Json(HttpStatusCode.OK, $$"""
                {
                  "items": [
                    {{OccurrenceJson("occ_rt_new1", "provider.timeout", "warning", now.AddMinutes(-1), "runtime new", null)}},
                    {{OccurrenceJson("occ_rt_old1", "provider.timeout", "warning", now.AddMinutes(-3), "runtime old", null)}}
                  ],
                  "total": 2
                }
                """);
        });
        await using var server = await StartAsync(
            data.Path,
            new Uri("http://runtime.test"),
            new HttpClient(handler));
        using var client = server.CreateClient();

        using var response = await client.GetAsync(
            "/api/diagnostics/occurrences?limit=2&offset=1&attempt=1&project=p1&connection=c1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(4, root.GetProperty("total").GetInt32());
        var ids = root.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("occurrenceId").GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(new[] { "occ_host_mid1", "occ_rt_old1" }, ids);
        Assert.NotNull(captured);
        var query = captured!.Query;
        Assert.Contains("attempt=1", query, StringComparison.Ordinal);
        Assert.Contains("project=p1", query, StringComparison.Ordinal);
        Assert.Contains("connection=c1", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_detail_includes_structured_step_diagnostics_beside_strings()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "runs.db");
        var store = new WorkflowRunStore(database);
        var now = DateTimeOffset.UtcNow;
        using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    inputs_json, error, created_at, updated_at)
                VALUES ('run-detail', 'pkg', '1.0.0', '/tmp/pkg', 'failed',
                    '{}', 'failed', $now, $now);
                INSERT INTO run_steps (
                    run_id, step_id, attempt, status, outputs_json,
                    diagnostics_json, started_at, finished_at)
                VALUES ('run-detail', 'draft', 1, 'failed', '{}',
                    '["legacy string"]', $now, $now);
                """;
            command.Parameters.AddWithValue("$now", now.ToString("O"));
            command.ExecuteNonQuery();
        }

        InsertOccurrence(
            store,
            "occ_step_error",
            "workflow.step-failed",
            DiagnosticSeverity.Error,
            now,
            "structured step failure",
            runId: "run-detail",
            stepId: "draft",
            attempt: 1,
            category: DiagnosticCategory.Workflow,
            boundary: DiagnosticSourceBoundary.WorkflowRuntime);
        await using var server = await StartAsync(data.Path, new Uri("http://127.0.0.1:1"));
        using var client = server.CreateClient();

        using var response = await client.GetAsync("/api/runs/run-detail");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var step = Assert.Single(
            document.RootElement.GetProperty("steps").EnumerateArray());
        Assert.Contains(
            step.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetString() == "legacy string");
        var diagnosticEvent = Assert.Single(
            step.GetProperty("diagnosticEvents").EnumerateArray());
        Assert.Equal("occ_step_error", diagnosticEvent.GetProperty("occurrenceId").GetString());
        Assert.Equal("workflow.step-failed", diagnosticEvent.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Runtime_client_sends_trace_and_keeps_one_structured_occurrence()
    {
        const string eventJson = """
            {
              "schema": "storyforge.diagnostic/v1",
              "occurrence_id": "occ_rt_abc123",
              "timestamp": "2026-12-18T12:00:00Z",
              "severity": "error",
              "code": "provider.rate-limited",
              "category": "provider",
              "source_boundary": "provider.adapter",
              "operation": "provider.call",
              "message": "Provider rate limited the request.",
              "trace_id": "trace-abc",
              "retryable": true,
              "fingerprint": "v1:0123456789abcdef0123456789abcdef",
              "fingerprint_version": "v1"
            }
            """;
        string? header = null;
        string? body = null;
        var handler = new StaticHandler(async request =>
        {
            header = request.Headers.TryGetValues("X-Request-Id", out var values)
                ? values.Single()
                : null;
            body = await request.Content!.ReadAsStringAsync();
            return Json(
                HttpStatusCode.TooManyRequests,
                $$"""{"error":"rate limited","diagnostic_events":[{{eventJson}}]}""");
        });
        using var http = new HttpClient(handler);
        using var client = new WorkflowStepRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: http);
        var request = new WorkflowStepRequest(
            "run-1",
            "workflow-1",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string>(),
            new Dictionary<string, System.Text.Json.Nodes.JsonNode?>(),
            "text",
            Attempt: 2,
            ProjectId: "project-1",
            TraceId: "trace-abc");

        var response = await client.ExecuteAsync(request);

        Assert.False(response.Succeeded);
        Assert.Equal("trace-abc", header);
        Assert.NotNull(body);
        using var bodyJson = JsonDocument.Parse(body!);
        Assert.Equal("trace-abc", bodyJson.RootElement.GetProperty("trace_id").GetString());
        var diagnostic = Assert.Single(response.DiagnosticEvents!);
        Assert.Equal("occ_rt_abc123", diagnostic.OccurrenceId);
        Assert.Equal("provider.rate-limited", diagnostic.Code);
        Assert.True(diagnostic.Retryable);
    }

    [Fact]
    public async Task Runtime_client_wraps_transport_failure_and_keeps_backward_compatibility()
    {
        using (var failureClient = new WorkflowStepRuntimeClient(
                   new Uri("http://runtime.test"),
                   httpClient: new HttpClient(new ThrowingHandler())))
        {
            var response = await failureClient.ExecuteAsync(Request("trace-fail"));
            Assert.False(response.Succeeded);
            var diagnostic = Assert.Single(response.DiagnosticEvents!);
            Assert.Equal("host.runtime-unreachable", diagnostic.Code);
            Assert.StartsWith("occ_host_", diagnostic.OccurrenceId, StringComparison.Ordinal);
            Assert.Equal("trace-fail", diagnostic.TraceId);
            Assert.Equal("run-1", diagnostic.RunId);
            Assert.Equal("draft", diagnostic.StepId);
        }

        using var legacyClient = new WorkflowStepRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: new HttpClient(
                new StaticHandler(_ => Json(
                    HttpStatusCode.OK,
                    """{"status":"succeeded","outputs":{},"diagnostics":["legacy"]}"""))));
        var legacy = await legacyClient.ExecuteAsync(Request("trace-legacy"));
        Assert.True(legacy.Succeeded);
        Assert.Equal(["legacy"], legacy.Diagnostics);
        Assert.Null(legacy.DiagnosticEvents);
    }

    [Fact]
    public async Task Occurrence_routes_require_read_scope_in_network_mode()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data.Path,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
        });
        using var owner = Client(server);
        var login = await owner.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "correct horse battery" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var csrf = ReadCsrf(login);
        var readToken = await CreateTokenAsync(owner, csrf, ["read"]);
        var runToken = await CreateTokenAsync(owner, csrf, ["run"]);

        using var anonymous = Client(server);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/diagnostics/occurrences")).StatusCode);

        using var runner = Client(server);
        runner.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", runToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await runner.GetAsync("/api/diagnostics/occurrences")).StatusCode);

        using var reader = Client(server);
        reader.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);
        using var readResponse = await reader.GetAsync("/api/diagnostics/occurrences");
        Assert.Equal(HttpStatusCode.Forbidden, readResponse.StatusCode);

        var adminToken = await CreateTokenAsync(owner, csrf, ["admin"]);
        using var administrator = Client(server);
        administrator.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", adminToken);
        using var adminResponse = await administrator.GetAsync(
            "/api/diagnostics/occurrences");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
    }

    [Fact]
    public void OpenApi_documents_occurrence_routes_and_schemas()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/diagnostics/occurrences", out _));
        Assert.True(paths.TryGetProperty("/api/diagnostics/occurrences/{occurrenceId}", out _));
        Assert.True(paths.TryGetProperty("/api/diagnostics/fingerprints", out _));
        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");
        foreach (var name in new[]
                 {
                     "DiagnosticOccurrence",
                     "DiagnosticOccurrenceList",
                     "DiagnosticFingerprintSummary",
                     "DiagnosticFingerprintList",
                     "ProblemDetailsResponse",
                 })
        {
            Assert.True(schemas.TryGetProperty(name, out _), name);
        }

        var error = schemas.GetProperty("WorkflowErrorResponse").GetProperty("properties");
        Assert.True(error.TryGetProperty("traceId", out _));
        var step = schemas.GetProperty("WorkflowRunStep").GetProperty("properties");
        Assert.True(step.TryGetProperty("diagnosticEvents", out _));
    }

    private static WorkflowStepRequest Request(string traceId) => new(
        "run-1",
        "workflow-1",
        "1.0.0",
        "draft",
        "text.generate",
        "1.0.0",
        new Dictionary<string, string>(),
        new Dictionary<string, System.Text.Json.Nodes.JsonNode?>(),
        "text",
        Attempt: 2,
        ProjectId: "project-1",
        TraceId: traceId);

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
        string? providerId = null,
        DiagnosticCategory? category = null,
        DiagnosticSourceBoundary? boundary = null,
        string? projectId = null,
        string? connectionId = null)
    {
        var resolvedCategory = category
            ?? (code.StartsWith("provider.", StringComparison.Ordinal)
                ? DiagnosticCategory.Provider
                : DiagnosticCategory.Host);
        var resolvedBoundary = boundary
            ?? (resolvedCategory == DiagnosticCategory.Provider
                ? DiagnosticSourceBoundary.ProviderAdapter
                : DiagnosticSourceBoundary.HostApi);
        var diagnosticEvent = DiagnosticFactory.CreateEvent(
            severity,
            resolvedCategory,
            resolvedBoundary,
            "test.operation",
            message,
            code: code,
            occurrenceId: occurrenceId,
            traceId: "trace-test-1",
            runId: runId,
            stepId: stepId,
            attempt: attempt,
            projectId: projectId,
            providerId: providerId,
            connectionId: connectionId,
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
        var category = severity == "debug" ? "runtime" : "provider";
        var now = timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'");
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
              "fingerprint": "v1:{{new string('a', 32)}}",
              "fingerprint_version": "v1"
            }
            """;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static async Task<WebServerHandle> StartAsync(
        string data,
        Uri runtimeBase,
        HttpClient? runtimeHttpClient = null)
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
            RuntimeHttpClient = runtimeHttpClient,
        });
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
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

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string ReadCsrf(HttpResponseMessage response)
    {
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return pair[(pair.IndexOf('=') + 1)..];
    }

    private static async Task<string> CreateTokenAsync(
        HttpClient owner,
        string csrf,
        string[] scopes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(new { name = "test", scopes }),
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        using var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("token").GetString()!;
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

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException("refused");
    }

    private sealed class StaticHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StaticHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            : this(request => Task.FromResult(handler(request)))
        {
        }

        public StaticHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => _handler(request);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-diagnostics-api-" + Guid.NewGuid().ToString("N"));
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
