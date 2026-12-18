using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Formerly silent conductor background/loop failures now produce one owned
/// warning occurrence without breaking later work.
/// </summary>
public sealed class ConductorDiagnosticsTests
{
    private static readonly WorkflowPackageLoader Loader =
        new(WorkflowStepTypeCatalog.Platform);

    [Fact]
    public async Task Lease_renewal_failure_creates_one_warning_occurrence()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var blocking = new BlockingRuntime();
            var store = new FailingRenewalStore(
                database,
                () => blocking.Started.Task.IsCompleted);
            var service = new WorkflowRunService(
                store,
                Loader,
                blocking,
                leaseDuration: TimeSpan.FromSeconds(2),
                leaseHeartbeat: TimeSpan.FromMilliseconds(100));
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            var running = service.ResumeAsync();
            await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(
                () => store.QueryDiagnosticOccurrences(
                    new() { Code = "host.lease-renewal-failed" }).Total == 1,
                TimeSpan.FromSeconds(5));

            blocking.Release.TrySetResult();
            await running;

            var occurrence = Assert.Single(store.QueryDiagnosticOccurrences(
                new() { Code = "host.lease-renewal-failed" }).Items);
            Assert.Equal(DiagnosticSeverity.Warning, occurrence.Severity);
            Assert.Equal(DiagnosticCategory.Host, occurrence.Category);
            Assert.Equal(DiagnosticSourceBoundary.HostConductor, occurrence.SourceBoundary);
            Assert.Equal(runId, occurrence.RunId);
            Assert.True(occurrence.Retryable);
            Assert.Contains("locked", occurrence.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(1, store.FailedRenewals);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_loop_failure_creates_one_warning_and_continues()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var store = new FailingListStore(database);
            var service = new WorkflowRunService(store, Loader, new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            using var stop = new CancellationTokenSource();
            var loop = service.ResumeLoopAsync(
                TimeSpan.FromMilliseconds(50),
                stop.Token);
            await WaitUntilAsync(
                () => store.QueryDiagnosticOccurrences(
                    new() { Code = "host.resume-loop-failed" }).Total == 1,
                TimeSpan.FromSeconds(5));
            await WaitUntilAsync(
                () => store.GetRun(runId)!.Status == WorkflowRunStatuses.Succeeded,
                TimeSpan.FromSeconds(5));
            stop.Cancel();
            await loop;

            var occurrence = Assert.Single(store.QueryDiagnosticOccurrences(
                new() { Code = "host.resume-loop-failed" }).Items);
            Assert.Equal(DiagnosticSeverity.Warning, occurrence.Severity);
            Assert.Equal(DiagnosticCategory.Host, occurrence.Category);
            Assert.Equal(DiagnosticSourceBoundary.HostConductor, occurrence.SourceBoundary);
            Assert.Null(occurrence.RunId);
            Assert.True(occurrence.Retryable);
            Assert.Equal(1, store.FailedListings);
            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    private static WorkflowPackage LoadPackage(string root)
    {
        var directory = Path.Combine(root, "conductor-package");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: conductor-diagnostics-test
            name: Conductor diagnostics test
            version: 1.0.0
            description: Generates one line.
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

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []));
    }

    private sealed class BlockingRuntime : IWorkflowStepRuntime
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []);
        }
    }

    private sealed class FailingRenewalStore : WorkflowRunStore
    {
        private readonly Func<bool> _shouldThrow;

        public FailingRenewalStore(string databasePath, Func<bool> shouldThrow)
            : base(databasePath)
        {
            _shouldThrow = shouldThrow;
        }

        public int FailedRenewals { get; private set; }

        public override bool RenewLease(
            string runId,
            string ownerId,
            DateTimeOffset expiresAt,
            DateTimeOffset? utcNow = null)
        {
            if (FailedRenewals == 0 && _shouldThrow())
            {
                FailedRenewals++;
                throw new IOException("The run database is locked.");
            }

            return base.RenewLease(runId, ownerId, expiresAt, utcNow);
        }
    }

    private sealed class FailingListStore : WorkflowRunStore
    {
        public FailingListStore(string databasePath)
            : base(databasePath)
        {
        }

        public int FailedListings { get; private set; }

        public override IReadOnlyList<WorkflowRunRecord> ListRuns(
            int limit = 50,
            int offset = 0,
            string? projectId = null,
            string? status = null,
            string? workflowId = null,
            string? workflowVersion = null)
        {
            if (FailedListings == 0)
            {
                FailedListings++;
                throw new IOException("The run database is locked.");
            }

            return base.ListRuns(
                limit,
                offset,
                projectId,
                status,
                workflowId,
                workflowVersion);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("The condition did not become true.");
            }

            await Task.Delay(25);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-conductor-diagnostics-{Guid.NewGuid():N}");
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
