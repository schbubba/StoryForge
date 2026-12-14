using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Resuming an interrupted run, through the service and the host route.</summary>
public sealed class RunResumeApiTests
{
    [Fact]
    public async Task Resume_continues_an_interrupted_run_without_repeating_a_step()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            // A host that died after the first step: the run is running, the
            // step is recorded, and its lease has expired.
            store.Transition(runId, WorkflowRunStatuses.Running, null, "run.started");
            store.StartStep(runId, "draft", 1);
            store.FinishStep(
                runId,
                "draft",
                1,
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["text"] = JsonValue.Create("The switchboard hummed."),
                },
                [],
                null,
                null,
                null);
            Assert.True(store.TryAcquireLease(
                runId,
                "dead-host",
                DateTimeOffset.UtcNow.AddMinutes(-1)));

            var resumed = service.Resume(runId);
            Assert.Equal(WorkflowRunStatuses.Running, resumed.Status);
            Assert.Contains(
                store.GetEvents(runId),
                item => item.Type == "run.resume_requested");

            await service.ExecuteAsync(runId);

            // The approval step waits, and the draft step did not run again.
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(0, runtime.Calls);
            Assert.Single(
                store.GetStepAttempts(runId),
                step => step.StepId == "draft");

            service.Decide(runId, "approve", "approved", "tester", null);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Single(
                store.GetStepAttempts(runId),
                step => step.StepId == "draft");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Host_refuses_to_resume_an_unknown_run()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync("/api/runs/missing/resume", null);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_to_resume_a_finished_run()
    {
        var data = TemporaryDirectory();
        try
        {
            var package = LoadPackage(data);
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(Path.Combine(data, "runs.db"));
            var project = projects.Create("Test", null);
            store.CreateRun("run_done", package, "{}", null, null, project.ProjectId);
            store.Transition(
                "run_done",
                WorkflowRunStatuses.Succeeded,
                null,
                "run.succeeded");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync("/api/runs/run_done/resume", null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                body.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_to_resume_a_waiting_run()
    {
        var data = TemporaryDirectory();
        try
        {
            var package = LoadPackage(data);
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(Path.Combine(data, "runs.db"));
            var project = projects.Create("Test", null);
            store.CreateRun("run_waiting", package, "{}", null, null, project.ProjectId);
            store.Transition(
                "run_waiting",
                WorkflowRunStatuses.WaitingForApproval,
                null,
                "run.waiting_for_approval");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync(
                "/api/runs/run_waiting/resume",
                null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                body.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Delete(data);
        }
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
        });
    }

    private static WorkflowPackageLoader Loader() =>
        new(WorkflowStepTypeCatalog.Platform);

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    private static WorkflowPackage LoadPackage(string root)
    {
        var directory = Path.Combine(root, "approval-test");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: approval-test
            name: Approval test
            version: 1.0.0
            description: Generates text and waits for one approval.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/decision.yaml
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
              - id: approve
                uses: human.approval@1.0.0
                description: Approve the draft.
                depends-on:
                  - draft
                config:
                  prompt: Approve the draft?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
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
        File.WriteAllText(
            Path.Combine(directory, "models", "decision.yaml"),
            """
            schema: storyforge.data-model/v1
            id: approval-decision
            name: Approval decision
            version: 1.0.0
            kind: object
            description: One decision.
            fields:
              - name: decision
                type: string
                required: true
                description: approved or rejected.
                constraints:
                  pattern: "^(approved|rejected)$"
              - name: actor
                type: string
                required: true
                description: Who decided.
              - name: note
                type: string
                required: false
                description: Why.
              - name: decidedAt
                type: string
                required: true
                description: When.
            """);

        var loaded = Loader().Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(d => d.Message)));
        return loaded.Package!;
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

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

    [Fact]
    public async Task A_run_that_this_host_executes_cannot_resume()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new BlockingRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            var execution = service.ExecuteAsync(runId);
            await runtime.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var error = Assert.Throws<InvalidOperationException>(() => service.Resume(runId));
            Assert.Contains("running on this host", error.Message, StringComparison.Ordinal);

            runtime.Release();
            await execution;
        }
        finally
        {
            Delete(root);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-run-resume-{Guid.NewGuid():N}");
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

    private sealed class BlockingRuntime : IWorkflowStepRuntime
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []);
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public int Calls { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []));
        }
    }
}
