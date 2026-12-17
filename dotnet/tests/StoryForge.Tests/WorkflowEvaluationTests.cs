using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// The generic evaluate step validates conditions and retry targets, keeps
/// internal evaluation history, passes feedback to a retried step and ends the
/// run with a useful explanation when retries are exhausted.
/// </summary>
public sealed class WorkflowEvaluationTests
{
    private static readonly WorkflowPackageLoader Loader =
        new(WorkflowStepTypeCatalog.Platform);

    private const string DefaultConditions =
        "[\n"
        + "  {\n"
        + "    \"id\": \"score\",\n"
        + "    \"field\": \"score\",\n"
        + "    \"operator\": \">=\",\n"
        + "    \"value\": 4,\n"
        + "    \"explanation\": \"Score must be at least 4.\"\n"
        + "  }\n"
        + "]";

    [Fact]
    public void Evaluate_contract_and_example_package_load()
    {
        var definition = WorkflowStepTypeCatalog.Platform.Definitions.Single(type =>
            type.Id == "evaluate" && type.Version == "1.0.0");
        var source = Assert.Single(definition.Inputs);
        Assert.Equal("source", source.Name);
        Assert.Equal(WorkflowDataKind.Object, source.Kind);
        Assert.True(source.Required);
        Assert.Empty(definition.Outputs);
        Assert.Contains(definition.Configuration, field => field.Name == "conditions" && !field.Required);
        Assert.Contains(definition.Configuration, field => field.Name == "model" && !field.Required);
        Assert.Contains(definition.Configuration, field => field.Name == "retryStep");
        Assert.Contains(definition.Configuration, field => field.Name == "maxRetries");
        Assert.Equal("0", definition.Configuration.Single(field => field.Name == "maxRetries").Default);
        Assert.True(WorkflowCapabilityCatalog.Platform.Supports("evaluation", "1.0.0"));

        var example = Loader.Load(
            Path.Combine(RepositoryRoot(), "workflows", "evaluate-retry-example"));
        Assert.True(example.IsValid, Describe(example.Diagnostics));
        var quality = example.Package!.Steps.Single(step => step.Id == "quality");
        Assert.Equal("evaluate", quality.TypeId);
        Assert.Equal("draft", quality.Configuration["retryStep"]);
        Assert.Equal("1", quality.Configuration["maxRetries"]);
        Assert.Contains("{{feedback}}", example.Package.Steps.Single(step => step.Id == "draft").Configuration["template"]);
    }

    [Fact]
    public void Invalid_evaluate_configurations_are_reported()
    {
        AssertInvalid(
            Manifest(conditionsJson: "["),
            "is not valid JSON");
        AssertInvalid(
            Manifest(conditionsJson: "{\"id\":\"score\"}"),
            "must be a JSON array");
        AssertInvalid(
            Manifest(conditionsJson: "[]"),
            "at least one condition");
        AssertInvalid(
            Manifest(
                conditionsJson:
                    "[\n"
                    + "  {\"id\":\"score\",\"field\":\"score\",\"operator\":\">=\",\"value\":4},\n"
                    + "  {\"id\":\"score\",\"field\":\"score\",\"operator\":\">=\",\"value\":3}\n"
                    + "]"),
            "used more than once");
        AssertInvalid(
            Manifest(
                conditionsJson:
                    "[{\"id\":\"score\",\"field\":\"score\",\"operator\":\"~=\",\"value\":4}]"),
            "operator '~='");
        AssertInvalid(
            Manifest(
                conditionsJson:
                    "[{\"id\":\"score\",\"field\":\"score\",\"operator\":\" >= \",\"value\":4}]"),
            "operator ' >= '");
        AssertInvalid(
            Manifest(
                conditionsJson:
                    "[{\"id\":\"score\",\"field\":\"missing\",\"operator\":\"==\",\"value\":1}]"),
            "does not declare");
        AssertInvalid(
            Manifest(
                conditionsJson:
                    "[{\"id\":\"score\",\"field\":\"score\",\"operator\":\">=\",\"value\":\"4\"}]"),
            "value does not match field type Integer");
        AssertInvalid(
            Manifest(
                conditionsJson:
                    "[{\"id\":\"score\",\"field\":\"score\",\"operator\":\">=\",\"value\":[4]}]"),
            "must be a string, number, boolean or null");
        AssertInvalid(
            Manifest(method: "model"),
            "'method' must be 'deterministic'");
        AssertInvalid(
            Manifest(
                conditionsJson: null,
                method: null,
                modelPath: "models/brief.yaml"),
            "must match source model");
        AssertInvalid(
            Manifest(conditionsJson: null, method: "deterministic"),
            "configuration needs 'conditions' or 'model'");
        AssertInvalid(Manifest(retryStep: "ghost"), "names missing step 'ghost'");
        AssertInvalid(Manifest(retryStep: "quality"), "must not name the evaluate step itself");
        AssertInvalid(
            Manifest(retryStep: "other", includeOtherStep: true),
            "must name an upstream step that source step 'draft' depends on");
        AssertInvalid(Manifest(maxRetries: "0"), "needs 'maxRetries' of at least 1");
        AssertInvalid(Manifest(retryStep: null), "'maxRetries' needs a 'retryStep'");
        AssertInvalid(Manifest(maxRetries: "21"), "must be between 0 and 20");
        AssertInvalid(
            Manifest(sourceFrom: "inputs.brief"),
            "must read an output of an earlier step");
        AssertInvalid(Manifest(conditionsJson: null), "conditions");
    }

    [Fact]
    public async Task A_passing_evaluation_keeps_its_structured_result()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest());
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.TypeId == "plan.generate"
                ? Draft(request, 5)
                : Evaluate(request));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(2, runtime.Requests.Count);
            var draftRequest = runtime.Requests.Single(request => request.StepId == "draft");
            Assert.Null(draftRequest.Feedback);
            var evaluateRequest = runtime.Requests.Single(request => request.StepId == "quality");
            Assert.Equal("result", evaluateRequest.OutputName);

            var evaluationStep = store.GetStep(runId, "quality")!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, evaluationStep.Status);
            Assert.Equal(1, evaluationStep.Attempt);
            using var evaluation = JsonDocument.Parse(evaluationStep.EvaluationJson!);
            Assert.True(evaluation.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal("deterministic", evaluation.RootElement.GetProperty("method").GetString());
            var condition = Assert.Single(
                evaluation.RootElement.GetProperty("conditions").EnumerateArray());
            Assert.Equal("score", condition.GetProperty("id").GetString());
            Assert.Equal(5, condition.GetProperty("actual").GetInt32());
            Assert.True(condition.GetProperty("passed").GetBoolean());

            Assert.Contains(store.GetEvents(runId), item => item.Type == "evaluation.completed");
            Assert.DoesNotContain(store.GetEvents(runId), item => item.Type == "evaluation.failed");
            Assert.Null(store.GetFeedback(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_failed_evaluation_routes_back_passes_feedback_and_keeps_history()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest());
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.TypeId == "plan.generate"
                ? Draft(request, request.Feedback is null ? 3 : 5)
                : Evaluate(request));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(4, runtime.Requests.Count);
            var draftRequests = runtime.Requests
                .Where(request => request.StepId == "draft")
                .ToArray();
            Assert.Equal(2, draftRequests.Length);
            Assert.Null(draftRequests[0].Feedback);
            var feedback = draftRequests[1].Feedback;
            Assert.NotNull(feedback);
            Assert.Equal("quality", feedback!.EvaluationStepId);
            Assert.Equal(1, feedback.Attempt);
            Assert.False(feedback.Passed);
            Assert.Contains("Score must be at least 4.", feedback.Summary);
            var failedCondition = Assert.Single(feedback.Conditions);
            Assert.Equal(3, failedCondition.Actual!.GetValue<int>());
            Assert.Equal(4, failedCondition.Expected!.GetValue<int>());

            var evaluateRequests = runtime.Requests
                .Where(request => request.StepId == "quality")
                .ToArray();
            Assert.Equal(2, evaluateRequests.Length);
            Assert.All(evaluateRequests, request => Assert.Null(request.Feedback));

            var attempts = store.GetStepAttempts(runId);
            Assert.Equal(
                [("draft", 1), ("quality", 1), ("draft", 2), ("quality", 2)],
                attempts.Select(step => (step.StepId, step.Attempt)));
            var draftAttempts = attempts.Where(step => step.StepId == "draft").ToArray();
            Assert.Equal(WorkflowRunStatuses.Superseded, draftAttempts[0].Status);
            Assert.Equal(WorkflowRunStatuses.Succeeded, draftAttempts[1].Status);
            Assert.Equal(
                [1, 2],
                store.ListArtifacts(runId)
                    .Where(artifact => artifact.StepId == "draft")
                    .Select(artifact => artifact.Attempt)
                    .OrderBy(attempt => attempt));
            var evaluateAttempts = attempts.Where(step => step.StepId == "quality").ToArray();
            Assert.Equal(WorkflowRunStatuses.Failed, evaluateAttempts[0].Status);
            Assert.Equal(WorkflowRunStatuses.Succeeded, evaluateAttempts[1].Status);
            using (var first = JsonDocument.Parse(evaluateAttempts[0].EvaluationJson!))
            {
                Assert.False(first.RootElement.GetProperty("passed").GetBoolean());
                Assert.Equal(
                    3,
                    first.RootElement.GetProperty("conditions")[0]
                        .GetProperty("actual").GetInt32());
            }

            using (var second = JsonDocument.Parse(evaluateAttempts[1].EvaluationJson!))
            {
                Assert.True(second.RootElement.GetProperty("passed").GetBoolean());
                Assert.Equal(
                    5,
                    second.RootElement.GetProperty("conditions")[0]
                        .GetProperty("actual").GetInt32());
            }

            var failedEvent = Assert.Single(
                store.GetEvents(runId),
                item => item.Type == "evaluation.failed");
            using (var payload = JsonDocument.Parse(failedEvent.PayloadJson))
            {
                Assert.True(payload.RootElement.GetProperty("retrying").GetBoolean());
                Assert.Equal("draft", payload.RootElement.GetProperty("retryStep").GetString());
                Assert.Equal(0, payload.RootElement.GetProperty("retriesUsed").GetInt32());
                Assert.Equal(1, payload.RootElement.GetProperty("maxRetries").GetInt32());
                Assert.Equal(
                    ["draft", "quality"],
                    payload.RootElement.GetProperty("resetSteps")
                        .EnumerateArray()
                        .Select(item => item.GetString()));
            }

            Assert.Contains(store.GetEvents(runId), item => item.Type == "step.superseded");
            Assert.Contains(store.GetEvents(runId), item => item.Type == "run.succeeded");
            Assert.Null(store.GetFeedback(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Exhausted_evaluation_retries_fail_with_a_terminal_explanation()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest());
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.TypeId == "plan.generate"
                ? Draft(request, 3)
                : Evaluate(request));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            var run = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.Failed, run.Status);
            Assert.Contains("evaluation failed after 2 attempt(s)", run.Error, StringComparison.Ordinal);
            Assert.Contains("(maxRetries 1)", run.Error, StringComparison.Ordinal);
            Assert.Contains("Score must be at least 4.", run.Error, StringComparison.Ordinal);
            Assert.Equal(4, runtime.Requests.Count);
            Assert.Equal(
                [1, 2],
                runtime.Requests
                    .Where(request => request.StepId == "draft")
                    .Select(request => request.Feedback is null ? 1 : 2));
            var evaluateAttempts = store.GetStepAttempts(runId)
                .Where(step => step.StepId == "quality")
                .ToArray();
            Assert.Equal([1, 2], evaluateAttempts.Select(step => step.Attempt));
            Assert.All(evaluateAttempts, step => Assert.Equal(WorkflowRunStatuses.Failed, step.Status));
            Assert.All(evaluateAttempts, step => Assert.NotNull(step.EvaluationJson));
            Assert.Equal(
                2,
                store.GetEvents(runId).Count(item => item.Type == "evaluation.failed"));
            var failedEvents = store.GetEvents(runId)
                .Where(item => item.Type == "evaluation.failed")
                .ToArray();
            Assert.Equal(2, failedEvents.Length);
            var terminalEvent = failedEvents[1];
            using (var payload = JsonDocument.Parse(terminalEvent.PayloadJson))
            {
                Assert.False(payload.RootElement.GetProperty("retrying").GetBoolean());
                Assert.Equal(1, payload.RootElement.GetProperty("retriesUsed").GetInt32());
                Assert.Equal(1, payload.RootElement.GetProperty("maxRetries").GetInt32());
            }

            Assert.Contains(store.GetEvents(runId), item => item.Type == "run.failed");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Multi_attempt_retry_is_bounded_and_reruns_dependents()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest(
                maxRetries: "2",
                includeEnhanceStep: true,
                sourceFrom: "enhance.result"));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request =>
            {
                if (request.StepId == "draft")
                {
                    var score = request.Feedback is null
                        ? 1
                        : request.Feedback.Attempt == 1 ? 2 : 5;
                    return Draft(request, score);
                }

                if (request.StepId == "enhance")
                {
                    return new WorkflowStepResponse(
                        WorkflowRunStatuses.Succeeded,
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                        {
                            [request.OutputName] = request.Inputs["source"]!.DeepClone(),
                        },
                        []);
                }

                return Evaluate(request);
            });
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(9, runtime.Requests.Count);
            var attempts = store.GetStepAttempts(runId);
            Assert.Equal(
                [("draft", 1), ("enhance", 1), ("quality", 1),
                 ("draft", 2), ("enhance", 2), ("quality", 2),
                 ("draft", 3), ("enhance", 3), ("quality", 3)],
                attempts.Select(step => (step.StepId, step.Attempt)));
            Assert.Equal(
                [WorkflowRunStatuses.Superseded, WorkflowRunStatuses.Superseded, WorkflowRunStatuses.Succeeded],
                attempts.Where(step => step.StepId == "draft").Select(step => step.Status));
            Assert.Equal(
                [WorkflowRunStatuses.Superseded, WorkflowRunStatuses.Superseded, WorkflowRunStatuses.Succeeded],
                attempts.Where(step => step.StepId == "enhance").Select(step => step.Status));
            Assert.Equal(
                [WorkflowRunStatuses.Failed, WorkflowRunStatuses.Failed, WorkflowRunStatuses.Succeeded],
                attempts.Where(step => step.StepId == "quality").Select(step => step.Status));
            var draftFeedback = runtime.Requests
                .Where(request => request.StepId == "draft")
                .Select(request => request.Feedback)
                .ToArray();
            Assert.Null(draftFeedback[0]);
            Assert.Equal(1, draftFeedback[1]!.Attempt);
            Assert.Equal(2, draftFeedback[2]!.Attempt);
            var failedEvents = store.GetEvents(runId)
                .Where(item => item.Type == "evaluation.failed")
                .ToArray();
            Assert.Equal(2, failedEvents.Length);
            using (var payload = JsonDocument.Parse(failedEvents[0].PayloadJson))
            {
                Assert.Equal(0, payload.RootElement.GetProperty("retriesUsed").GetInt32());
            }

            using (var payload = JsonDocument.Parse(failedEvents[1].PayloadJson))
            {
                Assert.Equal(1, payload.RootElement.GetProperty("retriesUsed").GetInt32());
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task An_approval_in_the_retry_reset_set_is_reopened()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest(
                maxRetries: "1",
                includeApprovalStep: true));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.StepId == "draft"
                ? Draft(request, request.Feedback is null ? 3 : 5)
                : Evaluate(request));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.WaitingForApproval, store.GetRun(runId)!.Status);

            service.Decide(runId, "signoff", "approved", "reviewer", null);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.WaitingForApproval, store.GetRun(runId)!.Status);
            var approvals = store.GetApprovals(runId)
                .Where(approval => approval.StepId == "signoff")
                .OrderBy(approval => approval.Round)
                .ToArray();
            Assert.Equal(
                ["approved", "changes_requested"],
                approvals.Select(approval => approval.Decision));
            Assert.Equal(2, runtime.Requests.Count(request => request.StepId == "draft"));
            var draftRequests = runtime.Requests
                .Where(request => request.StepId == "draft")
                .ToArray();
            Assert.NotNull(draftRequests[1].Feedback);
            Assert.Null(store.GetFeedback(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Pending_feedback_survives_project_backup_and_overwrite_restore()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest());
            var database = Path.Combine(root, "data", "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Evaluation backup", null);
            var runtime = new DelegateRuntime(request => request.StepId == "draft"
                ? request.Feedback is null
                    ? Draft(request, 3)
                    : new WorkflowStepResponse(
                        WorkflowRunStatuses.Failed,
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                        ["The retried draft failed."])
                : Evaluate(request));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: project.ProjectId);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            var pending = store.GetFeedback(runId, "draft");
            Assert.NotNull(pending);
            Assert.Equal("quality", pending!.EvaluationStepId);
            var archive = Path.Combine(root, "backup.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);

            var restoredDatabase = Path.Combine(root, "restored", "runs.db");
            var restoredStore = new WorkflowRunStore(restoredDatabase);
            _ = new ProjectStore(restoredDatabase);
            ProjectBackup.Restore(restoredDatabase, archive);
            var restored = restoredStore.GetFeedback(runId, "draft");
            Assert.NotNull(restored);
            Assert.Equal(pending.Summary, restored!.Summary);
            Assert.Equal(
                pending.Conditions[0].Explanation,
                restored.Conditions[0].Explanation);

            using (var connection = new SqliteConnection(
                $"Data Source={restoredStore.DatabasePath}"))
            {
                connection.Open();
                using var update = connection.CreateCommand();
                update.CommandText = """
                    UPDATE run_feedback SET feedback_json = $json
                    WHERE run_id = $run AND step_id = 'draft';
                    INSERT OR REPLACE INTO run_feedback (
                        run_id, step_id, evaluation_step_id, evaluation_attempt,
                        feedback_json, created_at)
                    VALUES ($run, 'quality', 'stale-step', 1, $json,
                        '2026-01-01T00:00:00.0000000+00:00');
                    """;
                update.Parameters.AddWithValue("$run", runId);
                update.Parameters.AddWithValue(
                    "$json",
                    "{\"evaluationStepId\":\"stale-step\",\"attempt\":1,\"passed\":false,\"summary\":\"stale\",\"conditions\":[]}");
                update.ExecuteNonQuery();
            }

            ProjectBackup.Restore(restoredStore.DatabasePath, archive, overwrite: true);
            Assert.Equal(
                "quality",
                restoredStore.GetFeedback(runId, "draft")!.EvaluationStepId);
            Assert.Null(restoredStore.GetFeedback(runId, "quality"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_failed_evaluation_without_retry_configuration_fails_immediately()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest(retryStep: null, maxRetries: null));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.TypeId == "plan.generate"
                ? Draft(request, 3)
                : Evaluate(request));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            var run = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.Failed, run.Status);
            Assert.Contains("(maxRetries 0)", run.Error, StringComparison.Ordinal);
            Assert.Contains("Score must be at least 4.", run.Error, StringComparison.Ordinal);
            Assert.Equal(2, runtime.Requests.Count);
            var attempts = store.GetStepAttempts(runId);
            Assert.Equal(2, attempts.Count);
            Assert.Equal(WorkflowRunStatuses.Succeeded, attempts[0].Status);
            Assert.Equal(WorkflowRunStatuses.Failed, attempts[1].Status);
            Assert.NotNull(attempts[1].EvaluationJson);
            Assert.DoesNotContain(store.GetEvents(runId), item => item.Type == "step.superseded");
            Assert.Null(store.GetFeedback(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task An_evaluation_operational_failure_does_not_route_a_retry()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest());
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.TypeId == "plan.generate"
                ? Draft(request, 3)
                : new WorkflowStepResponse(
                    WorkflowRunStatuses.Failed,
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                    ["The evaluator could not run."]));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            Assert.Equal("The evaluator could not run.", store.GetRun(runId)!.Error);
            Assert.Equal(2, runtime.Requests.Count);
            Assert.Equal(
                WorkflowRunStatuses.Failed,
                store.GetStep(runId, "quality")!.Status);
            Assert.DoesNotContain(store.GetEvents(runId), item => item.Type == "evaluation.failed");
            Assert.Null(store.GetFeedback(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task An_evaluate_response_without_evaluation_metadata_fails_the_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest());
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request => request.TypeId == "plan.generate"
                ? Draft(request, 5)
                : new WorkflowStepResponse(
                    WorkflowRunStatuses.Succeeded,
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                    []));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            var run = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.Failed, run.Status);
            Assert.Contains("returned no evaluation result", run.Error, StringComparison.Ordinal);
            Assert.Equal(2, runtime.Requests.Count);
            Assert.Equal(
                WorkflowRunStatuses.Failed,
                store.GetStep(runId, "quality")!.Status);
            Assert.Null(store.GetFeedback(runId, "draft"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Runtime_client_sends_feedback_and_reads_evaluation_metadata()
    {
        const string responseJson = """
            {
              "status": "succeeded",
              "outputs": {},
              "diagnostics": [],
              "evaluation": {
                "method": "deterministic",
                "passed": false,
                "summary": "1 of 1 condition(s) failed: score: Score must be at least 4.",
                "conditions": [
                  {
                    "id": "score",
                    "field": "score",
                    "operator": ">=",
                    "expected": 4,
                    "actual": 3,
                    "passed": false,
                    "explanation": "Score must be at least 4."
                  }
                ]
              }
            }
            """;
        var handler = new CapturingHandler(responseJson);
        using var http = new HttpClient(handler);
        using var client = new WorkflowStepRuntimeClient(new Uri("http://localhost"), httpClient: http);
        var feedback = new WorkflowEvaluationFeedback(
            "quality",
            1,
            false,
            "1 of 1 condition(s) failed.",
            [
                new WorkflowEvaluationConditionResult(
                    "score",
                    "score",
                    ">=",
                    JsonValue.Create(4),
                    JsonValue.Create(3),
                    false,
                    "Score must be at least 4."),
            ]);
        var request = new WorkflowStepRequest(
            "run_1",
            "evaluate-test",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            "text",
            Feedback: feedback);

        var response = await client.ExecuteAsync(request);

        Assert.NotNull(handler.RequestBody);
        using var body = JsonDocument.Parse(handler.RequestBody!);
        var sent = body.RootElement.GetProperty("feedback");
        Assert.Equal("quality", sent.GetProperty("evaluation_step_id").GetString());
        Assert.Equal(1, sent.GetProperty("attempt").GetInt32());
        Assert.False(sent.GetProperty("passed").GetBoolean());
        Assert.Equal(
            "Score must be at least 4.",
            sent.GetProperty("conditions")[0].GetProperty("explanation").GetString());
        Assert.NotNull(response.Evaluation);
        Assert.False(response.Evaluation!.Passed);
        Assert.Equal("deterministic", response.Evaluation.Method);
        var condition = Assert.Single(response.Evaluation.Conditions);
        Assert.Equal("score", condition.Id);
        Assert.Equal(3, condition.Actual!.GetValue<int>());
        Assert.Equal(4, condition.Expected!.GetValue<int>());
    }

    [Fact]
    public async Task Model_validation_retries_the_generator_with_feedback()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(Manifest(
                conditionsJson: null,
                method: null,
                modelPath: "models/note.yaml"));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new DelegateRuntime(request =>
            {
                if (request.StepId == "draft")
                {
                    if (request.Feedback is null)
                    {
                        return new WorkflowStepResponse(
                            WorkflowRunStatuses.Succeeded,
                            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                            {
                                ["plan"] = new JsonObject { ["title"] = "Draft" },
                            },
                            []);
                    }

                    return Draft(request, 5);
                }

                throw new InvalidOperationException(
                    "Model validation must run in the conductor.");
            });
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(package, Inputs(), projectId: "project_test");

            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            var draftRequests = runtime.Requests
                .Where(request => request.StepId == "draft")
                .ToArray();
            Assert.Equal(2, draftRequests.Length);
            Assert.NotNull(draftRequests[1].Feedback);
            Assert.Contains(
                "score",
                draftRequests[1].Feedback!.Conditions[0].Explanation,
                StringComparison.Ordinal);
            Assert.DoesNotContain(runtime.Requests, request => request.StepId == "quality");
            var quality = store.GetStep(runId, "quality")!;
            Assert.Equal(WorkflowRunStatuses.Succeeded, quality.Status);
            Assert.Contains("\"method\":\"model\"", quality.EvaluationJson, StringComparison.Ordinal);
            Assert.Equal(
                2,
                store.GetStepAttempts(runId).Count(attempt => attempt.StepId == "quality"));
        }
        finally
        {
            Delete(root);
        }
    }

    private static WorkflowStepResponse Draft(WorkflowStepRequest request, int score) => new(
        WorkflowRunStatuses.Succeeded,
        new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
        {
            [request.OutputName] = new JsonObject
            {
                ["title"] = "Draft",
                ["score"] = score,
            },
        },
        []);

    private static WorkflowStepResponse Evaluate(WorkflowStepRequest request)
    {
        var source = request.Inputs["source"]!.AsObject();
        var score = source["score"]!.GetValue<int>();
        var passed = score >= 4;
        var condition = new WorkflowEvaluationConditionResult(
            "score",
            "score",
            ">=",
            JsonValue.Create(4),
            JsonValue.Create(score),
            passed,
            "Score must be at least 4.");
        var result = new WorkflowEvaluationResult(
            "deterministic",
            passed,
            passed
                ? "All 1 condition(s) passed."
                : "1 of 1 condition(s) failed: score: Score must be at least 4.",
            [condition]);
        return new WorkflowStepResponse(
            WorkflowRunStatuses.Succeeded,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            [],
            Evaluation: result);
    }

    private static void AssertInvalid(string manifest, string expectedMessage)
    {
        var root = WritePackage(manifest);
        try
        {
            var diagnostics = Loader.Load(root).Diagnostics;
            Assert.Contains(
                diagnostics,
                diagnostic => diagnostic.Message.Contains(
                    expectedMessage,
                    StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    private static WorkflowPackage Load(string manifest)
    {
        var root = WritePackage(manifest);
        var result = Loader.Load(root);
        Assert.True(result.IsValid, Describe(result.Diagnostics));
        return result.Package!;
    }

    private static string WritePackage(string manifest)
    {
        var root = TemporaryDirectory();
        var models = Path.Combine(root, "models");
        Directory.CreateDirectory(models);
        File.WriteAllText(
            Path.Combine(root, "workflow.yaml"),
            manifest);
        File.WriteAllText(
            Path.Combine(models, "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: prompt
                type: string
                required: true
                description: The prompt.
            """);
        File.WriteAllText(
            Path.Combine(models, "note.yaml"),
            """
            schema: storyforge.data-model/v1
            id: note
            name: Note
            version: 1.0.0
            kind: object
            description: A note.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
              - name: score
                type: integer
                required: true
                description: The score.
            """);
        File.WriteAllText(
            Path.Combine(models, "decision.yaml"),
            """
            schema: storyforge.data-model/v1
            id: decision
            name: Decision
            version: 1.0.0
            kind: object
            description: An approval decision.
            fields:
              - name: decision
                type: string
                required: true
                description: The decision.
              - name: actor
                type: string
                required: true
                description: The reviewer.
              - name: note
                type: string
                description: An optional note.
              - name: decidedAt
                type: string
                required: true
                description: The decision time.
            """);
        return root;
    }

    private static string Manifest(
        string? conditionsJson = DefaultConditions,
        string? method = "deterministic",
        string? retryStep = "draft",
        string? maxRetries = "1",
        string sourceFrom = "draft.plan",
        bool includeOtherStep = false,
        bool includeEnhanceStep = false,
        bool includeApprovalStep = false,
        string? modelPath = null)
    {
        var previousStep = includeApprovalStep
            ? "signoff"
            : includeEnhanceStep ? "enhance" : "draft";
        var lines = new List<string>
        {
            "schema: storyforge.workflow/v2",
            "id: evaluate-test",
            "name: Evaluate test",
            "version: 1.0.0",
            "description: A package for the evaluate tests.",
            "runtime:",
            "  contract: storyforge.workflow-runtime/v1",
            "requirements:",
            "  capabilities:",
            "    - text-generation@1.0.0",
            "    - evaluation@1.0.0",
            "    - deterministic-transform@1.0.0",
            "    - approval@1.0.0",
            "inputs:",
            "  - name: brief",
            "    model: models/brief.yaml",
            "    required: true",
            "    description: The brief.",
            "models:",
            "  - path: models/brief.yaml",
            "  - path: models/note.yaml",
            "  - path: models/decision.yaml",
            "steps:",
            "  - id: draft",
            "    uses: plan.generate@1.0.0",
            "    description: Write a note.",
            "    config:",
            "      instruction: Write a note.",
            "      template: \"Write {{request}} {{feedback}}\"",
            "      format: json",
            "    inputs:",
            "      - name: request",
            "        model: models/brief.yaml",
            "        from: inputs.brief",
            "    outputs:",
            "      - name: plan",
            "        model: models/note.yaml",
        };
        if (includeEnhanceStep)
        {
            lines.AddRange(
            [
                "  - id: enhance",
                "    uses: data.select@1.0.0",
                "    description: Keep the note fields.",
                "    depends-on:",
                "      - draft",
                "    config:",
                "      fields: title,score",
                "    inputs:",
                "      - name: source",
                "        model: models/note.yaml",
                "        from: draft.plan",
                "    outputs:",
                "      - name: result",
                "        model: models/note.yaml",
            ]);
        }

        if (includeApprovalStep)
        {
            var approvalPrevious = includeEnhanceStep ? "enhance" : "draft";
            lines.AddRange(
            [
                "  - id: signoff",
                "    uses: human.approval@1.0.0",
                "    description: Approve the note.",
                "    depends-on:",
                "      - " + approvalPrevious,
                "    config:",
                "      prompt: Approve the note?",
                "    inputs:",
                "      - name: subject",
                "        model: models/note.yaml",
                "        from: " + (includeEnhanceStep ? "enhance.result" : "draft.plan"),
                "    outputs:",
                "      - name: decision",
                "        model: models/decision.yaml",
            ]);
        }

        lines.AddRange(
        [
            "  - id: quality",
            "    uses: evaluate@1.0.0",
            "    description: Check the note.",
            "    depends-on:",
            "      - " + previousStep,
        ]);
        if (includeApprovalStep)
        {
            lines.Add("      - draft");
        }

        lines.Add("    config:");
        if (method is not null)
        {
            lines.Add("      method: " + method);
        }

        if (modelPath is not null)
        {
            lines.Add("      model: " + modelPath);
        }

        if (conditionsJson is not null)
        {
            lines.Add("      conditions: |");
            lines.AddRange(
                conditionsJson.Split('\n').Select(line => "        " + line));
        }

        if (retryStep is not null)
        {
            lines.Add("      retryStep: " + retryStep);
        }

        if (maxRetries is not null)
        {
            lines.Add("      maxRetries: \"" + maxRetries + "\"");
        }

        lines.AddRange(
        [
            "    inputs:",
            "      - name: source",
            "        model: models/note.yaml",
            "        from: " + sourceFrom,
        ]);
        if (includeOtherStep)
        {
            lines.AddRange(
            [
                "  - id: other",
                "    uses: plan.generate@1.0.0",
                "    description: Write another note.",
                "    config:",
                "      instruction: Write another note.",
                "      template: \"{{instruction}} {{request}}\"",
                "      format: json",
                "    inputs:",
                "      - name: request",
                "        model: models/brief.yaml",
                "        from: inputs.brief",
                "    outputs:",
                "      - name: plan",
                "        model: models/note.yaml",
            ]);
        }

        return string.Join("\n", lines) + "\n";
    }

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "prompt": "Write a note." }"""),
        };

    private static string Describe(IReadOnlyList<WorkflowDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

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

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-evaluation-{Guid.NewGuid():N}");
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

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly string _responseJson;

        public CapturingHandler(string responseJson)
        {
            _responseJson = responseJson;
        }

        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json"),
            };
        }
    }
}
