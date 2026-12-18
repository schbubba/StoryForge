using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Conductor correlation and structured occurrence propagation across the
/// runtime boundary, including wrapper and expected-outcome rules.
/// </summary>
public sealed class WorkflowDiagnosticsTests
{
    private static readonly WorkflowPackageLoader Loader =
        new(WorkflowStepTypeCatalog.Platform);

    [Fact]
    public async Task Runtime_warning_is_persisted_with_request_trace_and_context()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            DiagnosticEvent? emitted = null;
            var runtime = new DelegateRuntime(request =>
            {
                emitted = DiagnosticFactory.CreateEvent(
                    DiagnosticSeverity.Warning,
                    DiagnosticCategory.Provider,
                    DiagnosticSourceBoundary.ProviderAdapter,
                    "provider.call",
                    "Provider asked us to slow down.",
                    code: "provider.rate-limited",
                    traceId: request.TraceId,
                    runId: request.RunId,
                    stepId: request.StepId,
                    attempt: request.Attempt,
                    providerId: request.Provider,
                    retryable: true,
                    details: new Dictionary<string, object?> { ["attempt"] = 1 });
                return new WorkflowStepResponse(
                    WorkflowRunStatuses.Succeeded,
                    Outputs(request),
                    [],
                    DiagnosticEvents: [emitted]);
            });
            var service = new WorkflowRunService(store, Loader, runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            var request = Assert.Single(runtime.Requests);
            Assert.True(Guid.TryParseExact(request.TraceId, "N", out _));
            Assert.NotNull(emitted);
            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal(emitted!.OccurrenceId, stored.OccurrenceId);
            Assert.Equal("provider.rate-limited", stored.Code);
            Assert.Equal(DiagnosticSeverity.Warning, stored.Severity);
            Assert.Equal(DiagnosticSourceBoundary.ProviderAdapter, stored.SourceBoundary);
            Assert.Equal(runId, stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
            Assert.Equal(request.TraceId, stored.TraceId);
            Assert.True(stored.Retryable);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Failed_runtime_response_with_an_occurrence_is_stored_once_without_a_wrapper()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            DiagnosticEvent? emitted = null;
            var runtime = new DelegateRuntime(request =>
            {
                emitted = DiagnosticFactory.CreateEvent(
                    DiagnosticSeverity.Error,
                    DiagnosticCategory.Provider,
                    DiagnosticSourceBoundary.ProviderAdapter,
                    "provider.call",
                    "The provider refused the request.",
                    code: "provider.authentication-failed",
                    traceId: request.TraceId,
                    runId: request.RunId,
                    stepId: request.StepId,
                    attempt: request.Attempt,
                    retryable: false);
                return new WorkflowStepResponse(
                    WorkflowRunStatuses.Failed,
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                    ["The provider refused the request."],
                    DiagnosticEvents: [emitted]);
            });
            var service = new WorkflowRunService(store, Loader, runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal(emitted!.OccurrenceId, stored.OccurrenceId);
            Assert.Equal("provider.authentication-failed", stored.Code);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Failed_response_without_a_runtime_occurrence_gets_one_host_wrapper()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(_ => new WorkflowStepResponse(
                WorkflowRunStatuses.Failed,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                ["Legacy runtime failure."]));
            var service = new WorkflowRunService(store, Loader, runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            var request = Assert.Single(runtime.Requests);
            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal("workflow.step-failed", stored.Code);
            Assert.Equal(DiagnosticSeverity.Error, stored.Severity);
            Assert.Equal(DiagnosticSourceBoundary.HostConductor, stored.SourceBoundary);
            Assert.Equal(DiagnosticCategory.Workflow, stored.Category);
            Assert.Equal(runId, stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
            Assert.Equal(request.TraceId, stored.TraceId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Runtime_transport_failure_creates_one_timed_out_host_occurrence()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(_ => throw new TimeoutException("The runtime timed out."));
            var service = new WorkflowRunService(store, Loader, runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            var request = Assert.Single(runtime.Requests);
            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal("host.runtime-timeout", stored.Code);
            Assert.Equal(DiagnosticCategory.Inference, stored.Category);
            Assert.Equal(DiagnosticSourceBoundary.HostConductor, stored.SourceBoundary);
            Assert.Equal(request.TraceId, stored.TraceId);
            Assert.Equal(runId, stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Connection_refusal_creates_one_operational_occurrence()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root, service: true);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(_ => throw new InvalidOperationException("not called"));
            var service = new WorkflowRunService(store, Loader, runtime);

            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            Assert.Empty(runtime.Requests);
            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal("workflow.connection-binding-missing", stored.Code);
            Assert.Equal(DiagnosticSourceBoundary.HostConductor, stored.SourceBoundary);
            Assert.Equal(runId, stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
            Assert.True(Guid.TryParseExact(stored.TraceId, "N", out _));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Invalid_run_input_is_an_expected_outcome_and_creates_no_occurrence()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(_ => throw new InvalidOperationException("not called"));
            var service = new WorkflowRunService(store, Loader, runtime);

            var runId = service.Start(
                package,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            Assert.Empty(runtime.Requests);
            Assert.Equal(0, store.QueryDiagnosticOccurrences(new()).Total);
        }
        finally
        {
            Delete(root);
        }
    }

    private static Dictionary<string, JsonNode?> Outputs(WorkflowStepRequest request) =>
        new(StringComparer.Ordinal)
        {
            [request.OutputName] = JsonValue.Create("The switchboard hummed."),
        };

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    private static WorkflowPackage LoadPackage(string root, bool service = false)
    {
        var directory = Path.Combine(root, service ? "service-package" : "diagnostic-package");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        var serviceLines = service
            ? "    service-kind: inference:openai\n    operation: chat"
            : string.Empty;
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: diagnostic-test
            name: Diagnostic test
            version: 1.0.0
            description: Generates one line for diagnostics tests.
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
            __SERVICE__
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
            """.Replace("__SERVICE__", serviceLines, StringComparison.Ordinal));
        File.WriteAllText(
            Path.Combine(directory, "models", "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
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
            Path.Combine(directory, "models", "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: draft-text
            name: Draft text
            version: 1.0.0
            kind: text
            description: Draft text.
            """);
        var loaded = Loader.Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private sealed class DelegateRuntime : IWorkflowStepRuntime
    {
        private readonly Func<WorkflowStepRequest, WorkflowStepResponse> _handler;

        public DelegateRuntime(Func<WorkflowStepRequest, WorkflowStepResponse> handler)
        {
            _handler = handler;
        }

        public List<WorkflowStepRequest> Requests { get; } = [];

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(_handler(request));
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-workflow-diagnostics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
