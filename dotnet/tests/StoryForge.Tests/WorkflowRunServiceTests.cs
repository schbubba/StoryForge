using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Runs pause for approval, survive a restart and keep their history.</summary>
public sealed class WorkflowRunServiceTests
{
    [Fact]
    public async Task A_run_pauses_for_approval_and_finishes_after_it()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);

            var runId = service.Start(package, Inputs());
            await service.ExecuteAsync(runId);

            var waiting = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.WaitingForApproval, waiting.Status);
            Assert.Equal("approve", store.GetPendingStepId(runId));
            var draft = store.GetStep(runId, "draft")!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, draft.Status);
            Assert.Equal(1, runtime.Calls);

            var decided = service.Decide(runId, "approve", "approved", "tester", "Looks good.");
            Assert.Equal(WorkflowRunStatuses.Running, decided.Status);

            await service.ExecuteAsync(runId);

            var finished = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, finished.Status);
            Assert.Equal(1, runtime.Calls);
            var approval = store.GetApproval(runId, "approve")!;
            Assert.Equal("approved", approval.Decision);
            Assert.Equal("tester", approval.Actor);
            Assert.Equal("Looks good.", approval.Note);
            Assert.Contains(
                store.GetEvents(runId),
                item => item.Type == "run.waiting_for_approval");
            Assert.Contains(store.GetEvents(runId), item => item.Type == "run.succeeded");
            Assert.Null(store.GetPendingStepId(runId));
            Assert.Equal(
                ["draft", "approve"],
                store.GetSteps(runId)
                    .Where(step => step.Status == WorkflowRunStatuses.Succeeded)
                    .Select(step => step.StepId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Cancel_during_a_step_keeps_the_run_cancelled()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new BlockingRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs());

            var execution = service.ExecuteAsync(runId);
            await runtime.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(service.Cancel(runId));
            runtime.Release.TrySetResult();
            await execution;

            Assert.Equal(WorkflowRunStatuses.Cancelled, store.GetRun(runId)!.Status);
            Assert.DoesNotContain(store.GetEvents(runId), item => item.Type == "run.succeeded");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_rejection_cancels_the_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs());
            await service.ExecuteAsync(runId);

            var decided = service.Decide(runId, "approve", "rejected", "tester", "Not yet.");

            Assert.Equal(WorkflowRunStatuses.Cancelled, decided.Status);
            Assert.Equal("approval.rejected", decided.Error);
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Cancelled, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_paused_run_resumes_in_a_new_service_instance()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var database = Path.Combine(root, "data", "runs.db");
            var first = new WorkflowRunService(
                new WorkflowRunStore(database),
                Loader(),
                new FakeRuntime());
            var runId = first.Start(package, Inputs());
            await first.ExecuteAsync(runId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                new WorkflowRunStore(database).GetRun(runId)!.Status);

            var restarted = new WorkflowRunService(
                new WorkflowRunStore(database),
                Loader(),
                new FakeRuntime());
            restarted.Decide(runId, "approve", "approved", "tester", null);
            await restarted.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                new WorkflowRunStore(database).GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Resume_runs_a_queued_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs());
            Assert.Equal(WorkflowRunStatuses.Queued, store.GetRun(runId)!.Status);

            await service.ResumeAsync();

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Cancel_stops_a_waiting_run_and_refuses_a_second_decision()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs());
            await service.ExecuteAsync(runId);

            service.Decide(runId, "approve", "approved", "tester", null);
            Assert.Throws<InvalidOperationException>(
                () => service.Decide(runId, "approve", "approved", "tester", null));

            Assert.True(service.Cancel(runId));
            Assert.False(service.Cancel(runId));
            Assert.Equal(WorkflowRunStatuses.Cancelled, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_false_condition_skips_the_step_and_its_dependents()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadConditionalPackage(
                root,
                "draft.text != 'The switchboard hummed.'");
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs());

            await service.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(1, runtime.Calls);

            var resumedStore = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var resumedRuntime = new FakeRuntime();
            var resumed = new WorkflowRunService(resumedStore, Loader(), resumedRuntime);
            resumed.Decide(runId, "approve", "approved", "tester", null);
            await resumed.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                resumedStore.GetRun(runId)!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "optional")!.Status);
            resumed.Decide(runId, "final", "approved", "tester", null);
            await resumed.ExecuteAsync(runId);

            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                resumedStore.GetRun(runId)!.Status);
            Assert.Equal(0, resumedRuntime.Calls);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "revise")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "finish")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                resumedStore.GetStep(runId, "review")!.Status);
            Assert.Null(resumedStore.GetStep(runId, "revise")!.StartedAt);
            var events = resumedStore.GetEvents(runId);
            Assert.Contains(events, item => item.Type == "step.skipped");
            Assert.DoesNotContain(
                events,
                item => item.Type == "step.started"
                    && item.PayloadJson.Contains("revise", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_true_condition_runs_the_step()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadConditionalPackage(
                root,
                "draft.text == 'The switchboard hummed.'");
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new FakeRuntime();
            var service = new WorkflowRunService(store, Loader(), runtime);
            var runId = service.Start(package, Inputs());

            await service.ExecuteAsync(runId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(1, runtime.Calls);

            service.Decide(runId, "approve", "approved", "tester", null);
            await service.ExecuteAsync(runId);
            Assert.Equal(
                WorkflowRunStatuses.WaitingForApproval,
                store.GetRun(runId)!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Skipped,
                store.GetStep(runId, "optional")!.Status);
            service.Decide(runId, "final", "approved", "tester", null);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(4, runtime.Calls);
            Assert.Equal(
                ["draft", "approve", "revise", "finish", "review", "final"],
                store.GetSteps(runId)
                    .Where(step => step.Status == WorkflowRunStatuses.Succeeded)
                    .Select(step => step.StepId));
        }
        finally
        {
            Delete(root);
        }
    }

    private static WorkflowPackageLoader Loader() =>
        new(WorkflowStepTypeCatalog.Platform);

    private static WorkflowPackage LoadConditionalPackage(string root, string condition)
    {
        var directory = Path.Combine(root, "condition-test");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: condition-test
            name: Condition test
            version: 1.0.0
            description: Generates text and skips a step on a condition.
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
              - path: models/review.yaml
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
              - id: revise
                uses: text.generate@1.0.0
                description: Revise the draft.
                depends-on:
                  - draft
                when: __WHEN__
                config:
                  instruction: Revise one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: finish
                uses: text.generate@1.0.0
                description: Finish after the revision.
                depends-on:
                  - revise
                config:
                  instruction: Finish one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: review
                uses: text.review@1.0.0
                description: Review the revision.
                depends-on:
                  - revise
                config:
                  rubric: Check one line.
                  format: json
                  template: |
                    {{rubric}}
                    {{text}}
                inputs:
                  - name: text
                    model: models/text.yaml
                    from: revise.text
                outputs:
                  - name: result
                    model: models/review.yaml
              - id: optional
                uses: human.approval@1.0.0
                description: Optional approval.
                depends-on:
                  - approve
                  - draft
                when: "draft.text == 'never'"
                config:
                  prompt: Optional approval?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
              - id: final
                uses: human.approval@1.0.0
                description: Final approval.
                depends-on:
                  - approve
                config:
                  prompt: Final approval?
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """
                .Replace("__WHEN__", condition, StringComparison.Ordinal));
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
            id: generated-text
            name: Generated text
            version: 1.0.0
            kind: text
            description: Generated text.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "review.yaml"),
            """
            schema: storyforge.data-model/v1
            id: review
            name: Review
            version: 1.0.0
            kind: object
            description: One review.
            fields:
              - name: score
                type: integer
                required: true
                description: Score.
                constraints:
                  minimum: 1
                  maximum: 5
              - name: notes
                type: string
                required: true
                description: Notes.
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
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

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
        Assert.True(loaded.IsValid, string.Join(Environment.NewLine, loaded.Diagnostics.Select(d => d.Message)));
        return loaded.Package!;
    }

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public int Calls { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = request.TypeId == "text.review"
                        ? JsonNode.Parse("""{"score":3,"notes":"Good."}""")
                        : JsonValue.Create("The switchboard hummed."),
                },
                []));
        }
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
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-run-service-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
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
