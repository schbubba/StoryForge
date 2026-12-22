using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>The workflow run command executes a package and writes its outputs.</summary>
public sealed class WorkflowCommandRunTests
{
    [Fact]
    public async Task Run_writes_outline_draft_and_review()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "inputs.json");
        var output = Path.Combine(directory, "out");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "brief": {
                "title": "The Quiet Part",
                "premise": "A dispatcher hears a voice from eleven years ago.",
                "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                "constraints": ["No supernatural explanation."],
                "maxScenes": 2
              },
              "context": {
                "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                "canon": [],
                "priorEvents": [],
                "summary": "Mara is alone on the night desk."
              }
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var service = Service(directory, runtime);
            var (command, projectId) = Command(directory, runtime);
            using var standardOutput = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    PackageId: "short-drama-episode",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                standardOutput,
                new StringWriter());

            Assert.Equal(0, exit);
            Assert.Equal(3, runtime.Requests.Count);
            Assert.Equal("plan.generate", runtime.Requests[0].TypeId);
            Assert.Equal("The Quiet Part", runtime.Requests[0].Inputs["request"]!["title"]!.GetValue<string>());
            Assert.NotNull(runtime.Requests[1].Inputs["plan"]);
            Assert.Equal(
                "The switchboard hummed.",
                runtime.Requests[2].Inputs["text"]!.GetValue<string>());
            Assert.True(File.Exists(Path.Combine(output, "outline.plan.json")));
            Assert.True(File.Exists(Path.Combine(output, "draft.text.txt")));
            Assert.True(File.Exists(Path.Combine(output, "review.result.json")));
            var record = await File.ReadAllTextAsync(Path.Combine(output, "run.json"));
            Assert.Contains("\"status\": \"succeeded\"", record);
            Assert.Contains("\"requestId\": \"req-test\"", record);

            var runId = standardOutput.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.StartsWith("run=", StringComparison.Ordinal))[4..]
                .Trim();
            var artifacts = service.Store.ListArtifacts(runId);
            Assert.Equal(3, artifacts.Count);
            foreach (var artifact in artifacts)
            {
                var artifactPath = Path.Combine(
                    Path.GetDirectoryName(service.Store.DatabasePath)!,
                    artifact.RelativePath);
                Assert.True(File.Exists(artifactPath), artifactPath);
                var hash = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            await File.ReadAllBytesAsync(artifactPath)))
                    .ToLowerInvariant();
                Assert.Equal(artifact.ArtifactId, hash);
                Assert.StartsWith("step:", artifact.Source, StringComparison.Ordinal);
            }

            using var listing = new StringWriter();
            var listExit = await new WorkflowCommand(service).ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Artifacts,
                    RunId: runId,
                    DataDirectory: Path.Combine(directory, "data")),
                listing,
                new StringWriter());
            Assert.Equal(0, listExit);
            Assert.Contains("artifact=", listing.ToString(), StringComparison.Ordinal);
            Assert.Contains("source=step:", listing.ToString(), StringComparison.Ordinal);

            // The command must work through the real application dispatch, not
            // only when the caller supplies a run service directly.
            using var cliListing = new StringWriter();
            var cliExit = await Application.RunAsync(
                [
                    "workflow", "artifacts", runId,
                    "--data", Path.Combine(directory, "data"),
                ],
                cliListing,
                new StringWriter());
            Assert.Equal(0, cliExit);
            Assert.Contains("artifact=", cliListing.ToString(), StringComparison.Ordinal);
            Assert.Contains("source=step:", cliListing.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Run_statement_of_work_package_maps_intake_and_writes_draft_artifact()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(
            RepositoryRoot(),
            "workflows",
            "statement-of-work",
            "examples",
            "intake.json");
        var output = Path.Combine(directory, "out");
        var runtime = new FakeStepRuntime();
        try
        {
            var service = Service(directory, runtime);
            var (command, projectId) = Command(directory, runtime);
            using var standardOutput = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    PackageId: "statement-of-work",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                standardOutput,
                new StringWriter());

            Assert.Equal(0, exit);
            var request = Assert.Single(runtime.Requests);
            Assert.Equal("text.generate", request.TypeId);
            Assert.Contains("{{request}}", request.Configuration["template"], StringComparison.Ordinal);
            var intake = request.Inputs["request"]!;
            Assert.Equal("Acme Client", intake["clientName"]!.GetValue<string>());
            Assert.Equal("Acme advisory engagement", intake["engagementTitle"]!.GetValue<string>());
            Assert.Equal("advisory", intake["serviceLine"]!.GetValue<string>());
            Assert.Equal(
                ["advisory"],
                intake["requestedServices"]!.AsArray()
                    .Select(value => value!.GetValue<string>())
                    .ToArray());
            Assert.Equal("high", intake["urgency"]!.GetValue<string>());
            Assert.Equal(
                "Advisory scope confirmed during the intake call.",
                intake["intakeSummary"]!.GetValue<string>());
            Assert.Equal(25000, intake["budgetAmount"]!.GetValue<int>());

            var draftOutput = Path.Combine(output, "draft.text.txt");
            Assert.True(File.Exists(draftOutput));
            Assert.Contains(
                "The switchboard hummed.",
                await File.ReadAllTextAsync(draftOutput),
                StringComparison.Ordinal);
            var record = await File.ReadAllTextAsync(Path.Combine(output, "run.json"));
            Assert.Contains("\"status\": \"succeeded\"", record, StringComparison.Ordinal);

            var runId = standardOutput.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.StartsWith("run=", StringComparison.Ordinal))[4..]
                .Trim();
            var artifact = Assert.Single(service.Store.ListProjectArtifacts(projectId));
            Assert.Equal("statement-of-work:draft", artifact.ArtifactId);
            Assert.Equal(1, artifact.Version);
            Assert.Equal(runId, artifact.RunId);
            Assert.Equal("draft", artifact.StepId);
            var artifactPath = Path.Combine(
                directory,
                "data",
                artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(artifactPath));
            Assert.Contains(
                "The switchboard hummed.",
                await File.ReadAllTextAsync(artifactPath),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Approve_rewrites_the_run_snapshot_with_the_final_status()
    {
        var directory = TemporaryDirectory();
        var workflows = Path.Combine(directory, "workflows");
        WritePendingPackage(workflows);
        var inputs = Path.Combine(directory, "inputs.json");
        await File.WriteAllTextAsync(inputs, "{ \"brief\": { \"title\": \"The Quiet Part\" } }");
        var output = Path.Combine(directory, "out");
        var data = Path.Combine(directory, "data");
        var runtime = new FakeStepRuntime();

        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var runOutput = new StringWriter();
            var runExit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    workflows,
                    PackageId: "pending-approval",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: data,
                    ProjectId: projectId),
                runOutput,
                new StringWriter());

            Assert.Equal(0, runExit);
            var runId = runOutput.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.StartsWith("run=", StringComparison.Ordinal))[4..]
                .Trim();
            var snapshotPath = Path.Combine(output, "run.json");
            var paused = await File.ReadAllTextAsync(snapshotPath);
            Assert.Contains("\"status\": \"waiting_for_approval\"", paused, StringComparison.Ordinal);

            using var approveOutput = new StringWriter();
            var approveExit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Approve,
                    RunId: runId,
                    StepId: "approval",
                    Decision: "approved",
                    DataDirectory: data),
                approveOutput,
                new StringWriter());

            Assert.Equal(0, approveExit);
            var finished = await File.ReadAllTextAsync(snapshotPath);
            Assert.Contains("\"status\": \"succeeded\"", finished, StringComparison.Ordinal);
            Assert.DoesNotContain("waiting_for_approval", finished, StringComparison.Ordinal);
            Assert.Contains("\"stepId\": \"approval\"", finished, StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Cancel_rewrites_the_run_snapshot_with_the_final_status()
    {
        var directory = TemporaryDirectory();
        var workflows = Path.Combine(directory, "workflows");
        WritePendingPackage(workflows);
        var inputs = Path.Combine(directory, "inputs.json");
        await File.WriteAllTextAsync(inputs, "{ \"brief\": { \"title\": \"The Quiet Part\" } }");
        var output = Path.Combine(directory, "out");
        var data = Path.Combine(directory, "data");

        try
        {
            var (command, projectId) = Command(directory, new FakeStepRuntime());
            using var runOutput = new StringWriter();
            var runExit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    workflows,
                    PackageId: "pending-approval",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: data,
                    ProjectId: projectId),
                runOutput,
                new StringWriter());

            Assert.Equal(0, runExit);
            var runId = runOutput.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .First(line => line.StartsWith("run=", StringComparison.Ordinal))[4..]
                .Trim();

            using var cancelOutput = new StringWriter();
            var cancelExit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Cancel,
                    RunId: runId,
                    DataDirectory: data),
                cancelOutput,
                new StringWriter());

            Assert.Equal(0, cancelExit);
            var snapshot = await File.ReadAllTextAsync(Path.Combine(output, "run.json"));
            Assert.Contains("\"status\": \"cancelled\"", snapshot, StringComparison.Ordinal);
            Assert.DoesNotContain("waiting_for_approval", snapshot, StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void Store_adds_the_output_column_to_an_older_database()
    {
        var directory = TemporaryDirectory();
        var database = Path.Combine(directory, "data", "runs.db");
        var outPath = Path.Combine(directory, "out");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            using (var connection = new SqliteConnection($"Data Source={database};"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE runs (
                        run_id TEXT PRIMARY KEY,
                        workflow_id TEXT NOT NULL,
                        workflow_version TEXT NOT NULL,
                        package_path TEXT NOT NULL,
                        status TEXT NOT NULL,
                        provider TEXT NULL,
                        model TEXT NULL,
                        inputs_json TEXT NOT NULL,
                        error TEXT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL
                    );
                    INSERT INTO runs VALUES (
                        'run_old', 'demo', '1.0.0', 'workflows/demo', 'succeeded',
                        NULL, NULL, '{}', NULL,
                        '2026-01-01T00:00:00.0000000+00:00',
                        '2026-01-01T00:00:00.0000000+00:00');
                    """;
                command.ExecuteNonQuery();
            }

            var store = new WorkflowRunStore(database);
            var run = store.GetRun("run_old");
            Assert.NotNull(run);
            Assert.Equal(WorkflowRunStatuses.Succeeded, run.Status);
            Assert.Null(run.OutPath);

            store.SetOutPath("run_old", outPath);
            Assert.Equal(outPath, store.GetRun("run_old")!.OutPath);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void Store_adds_the_approval_round_to_an_older_database()
    {
        var directory = TemporaryDirectory();
        var database = Path.Combine(directory, "data", "runs.db");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            using (var connection = new SqliteConnection($"Data Source={database};"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE approvals (
                        run_id TEXT NOT NULL,
                        step_id TEXT NOT NULL,
                        decision TEXT NOT NULL,
                        actor TEXT NOT NULL,
                        note TEXT NULL,
                        decided_at TEXT NOT NULL,
                        PRIMARY KEY (run_id, step_id)
                    );
                    INSERT INTO approvals VALUES (
                        'run_old', 'approve', 'approved', 'tester', NULL,
                        '2026-01-01T00:00:00.0000000+00:00');
                    """;
                command.ExecuteNonQuery();
            }

            var store = new WorkflowRunStore(database);
            var approval = store.GetApproval("run_old", "approve");
            Assert.NotNull(approval);
            Assert.Equal(1, approval.Round);
            Assert.Equal("approved", approval.Decision);

            Assert.True(store.RecordApproval(
                "run_old", "approve", 2, "changes_requested", "tester", "Again."));
            Assert.Equal(2, store.GetApproval("run_old", "approve")!.Round);
            Assert.Equal(2, store.GetApprovals("run_old").Count);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Run_returns_3_for_missing_inputs()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "inputs.json");
        await File.WriteAllTextAsync(inputs, "{}");
        var runtime = new FakeStepRuntime();

        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var (command, projectId) = Command(directory, runtime);
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    PackageId: "short-drama-episode",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: null,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error);

            Assert.Equal(3, exit);
            Assert.Contains("Workflow input 'brief' is required.", error.ToString());
            Assert.Empty(runtime.Requests);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_continues_after_one_run_fails()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        var output = Path.Combine(directory, "out");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {
                    "brief": {
                      "title": "Good Episode",
                      "premise": "A quiet night.",
                      "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                      "constraints": ["No supernatural explanation."],
                      "maxScenes": 1
                    },
                    "context": {
                      "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                      "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                      "canon": [],
                      "priorEvents": [],
                      "summary": "Mara is alone."
                    }
                  }
                },
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {
                    "brief": {
                      "title": "Fail Episode",
                      "premise": "This one fails.",
                      "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                      "constraints": ["No supernatural explanation."],
                      "maxScenes": 1
                    },
                    "context": {
                      "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                      "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                      "canon": [],
                      "priorEvents": [],
                      "summary": "Mara is alone."
                    }
                  }
                }
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var service = Service(directory, runtime);
            var (command, projectId) = Command(directory, runtime);
            using var standardOutput = new StringWriter();
            using var standardError = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    OutPath: output,
                    Provider: "local",
                    Model: "model-1",
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                standardOutput,
                standardError);

            Assert.Equal(4, exit);
            Assert.Equal(4, runtime.Requests.Count);
            Assert.All(runtime.Requests, request =>
            {
                Assert.Equal("local", request.Provider);
                Assert.Equal("model-1", request.Model);
            });
            Assert.Contains("index=1", standardOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("index=2", standardOutput.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("episode=", standardOutput.ToString(), StringComparison.Ordinal);
            var batchPath = Path.Combine(output, "batch.json");
            var batch = await File.ReadAllTextAsync(batchPath);
            Assert.Contains("\"index\": 1", batch, StringComparison.Ordinal);
            Assert.Contains("\"runs\": [", batch, StringComparison.Ordinal);
            Assert.Contains("\"workflowId\": \"short-drama-episode\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"workflowVersion\": \"1.0.0\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"status\": \"succeeded\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"status\": \"failed\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"error\": null", batch, StringComparison.Ordinal);
            Assert.Contains("\"error\": \"The plan failed.\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"started\": 2", batch, StringComparison.Ordinal);
            Assert.Contains("\"failed\": 1", batch, StringComparison.Ordinal);
            var failedRun = service.Store.ListRuns().Single(run => run.Status == "failed");
            Assert.Empty(service.Store.ListArtifacts(failedRun.RunId));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_runs_different_packages_in_one_manifest()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        var output = Path.Combine(directory, "out");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "example-story",
                  "version": "1.0.0",
                  "inputs": {
                    "request": {
                      "title": "A Small Story",
                      "premise": "A quiet room."
                    }
                  }
                },
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {
                    "brief": {
                      "title": "Good Episode",
                      "premise": "A quiet night.",
                      "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                      "constraints": ["No supernatural explanation."],
                      "maxScenes": 1
                    },
                    "context": {
                      "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                      "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                      "canon": [],
                      "priorEvents": [],
                      "summary": "Mara is alone."
                    }
                  }
                }
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var standardOutput = new StringWriter();
            using var standardError = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                standardOutput,
                standardError);

            Assert.Equal(0, exit);
            Assert.Equal(5, runtime.Requests.Count);
            var batch = await File.ReadAllTextAsync(Path.Combine(output, "batch.json"));
            Assert.Contains("\"workflowId\": \"example-story\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"workflowId\": \"short-drama-episode\"", batch, StringComparison.Ordinal);
            Assert.DoesNotContain("\"status\": \"failed\"", batch, StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_preflights_every_run_before_starting()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {
                    "brief": {
                      "title": "Good Episode",
                      "premise": "A quiet night.",
                      "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                      "constraints": ["No supernatural explanation."],
                      "maxScenes": 1
                    },
                    "context": {
                      "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                      "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                      "canon": [],
                      "priorEvents": [],
                      "summary": "Mara is alone."
                    }
                  }
                },
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {}
                }
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error);

            Assert.Equal(3, exit);
            Assert.Contains(
                "Batch run 2: Workflow input 'brief' is required.",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Empty(runtime.Requests);
            var store = new WorkflowRunStore(Path.Combine(directory, "data", "runs.db"));
            Assert.Empty(store.ListRuns());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_preflights_direct_step_inputs_before_starting()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "example-story",
                  "version": "1.0.0",
                  "inputs": {
                    "request": {
                      "title": "A Small Story",
                      "premise": "A quiet room."
                    }
                  }
                },
                {
                  "id": "example-story",
                  "version": "1.0.0",
                  "inputs": {}
                }
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error);

            Assert.Equal(3, exit);
            Assert.Contains(
                "Batch run 2: Step 'draft' input 'request' is required.",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Empty(runtime.Requests);
            var store = new WorkflowRunStore(Path.Combine(directory, "data", "runs.db"));
            Assert.Empty(store.ListRuns());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_preflights_invalid_direct_step_inputs_before_starting()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "example-story",
                  "version": "1.0.0",
                  "inputs": {
                    "request": {
                      "title": "A Small Story",
                      "premise": "A quiet room."
                    }
                  }
                },
                {
                  "id": "example-story",
                  "version": "1.0.0",
                  "inputs": {
                    "request": {}
                  }
                }
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error);

            Assert.Equal(3, exit);
            Assert.Contains(
                "Batch run 2: Step 'draft' input 'request':",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Empty(runtime.Requests);
            var store = new WorkflowRunStore(Path.Combine(directory, "data", "runs.db"));
            Assert.Empty(store.ListRuns());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_rolls_back_when_a_later_start_fails()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "example-story",
                  "version": "1.0.0",
                  "inputs": {
                    "request": {
                      "title": "A Small Story",
                      "premise": "A quiet room."
                    }
                  }
                },
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {
                    "brief": {
                      "title": "Good Episode",
                      "premise": "A quiet night.",
                      "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                      "constraints": ["No supernatural explanation."],
                      "maxScenes": 1
                    },
                    "context": {
                      "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                      "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                      "canon": [],
                      "priorEvents": [],
                      "summary": "Mara is alone."
                    }
                  }
                }
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var (command, projectId) = Command(directory, runtime);
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var second = loader.Load(
                Path.Combine(RepositoryRoot(), "workflows", "short-drama-episode"));
            Assert.True(second.IsValid);
            Assert.NotNull(second.Package);
            var hash = PackageContentHash.Compute(second.Package.RootDirectory);
            var packages = ProjectStorage.PackagesDirectory(
                Path.Combine(directory, "data", "runs.db"),
                projectId);
            Directory.CreateDirectory(packages);
            await File.WriteAllTextAsync(Path.Combine(packages, hash), "blocked");

            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error);

            Assert.Equal(4, exit);
            Assert.Contains("Batch start failed:", error.ToString(), StringComparison.Ordinal);
            var store = new WorkflowRunStore(Path.Combine(directory, "data", "runs.db"));
            Assert.Empty(store.ListRuns());
            var reportPath = Path.Combine(directory, "data", "batch.json");
            Assert.True(File.Exists(reportPath));
            var report = await File.ReadAllTextAsync(reportPath);
            Assert.Contains("\"total\": 2", report, StringComparison.Ordinal);
            Assert.Contains("\"started\": 0", report, StringComparison.Ordinal);
            Assert.Contains("\"failed\": 0", report, StringComparison.Ordinal);
            Assert.Contains("\"error\":", report, StringComparison.Ordinal);
            Assert.Contains("\"runs\": []", report, StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_cancel_cancels_every_queued_run()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                { "id": "example-story", "version": "1.0.0", "inputs": { "request": { "title": "One", "premise": "A room." } } },
                { "id": "example-story", "version": "1.0.0", "inputs": { "request": { "title": "Two", "premise": "A room." } } },
                { "id": "example-story", "version": "1.0.0", "inputs": { "request": { "title": "Three", "premise": "A room." } } }
              ]
            }
            """);

        var cancellation = new CancellationTokenSource();
        var runtime = new FakeStepRuntime
        {
            BeforeExecute = () => cancellation.Cancel(),
        };
        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    OutPath: Path.Combine(directory, "out"),
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error,
                cancellation.Token);

            Assert.Equal(130, exit);
            var store = new WorkflowRunStore(Path.Combine(directory, "data", "runs.db"));
            var runs = store.ListRuns();
            Assert.Equal(3, runs.Count);
            Assert.All(
                runs,
                run => Assert.Equal(WorkflowRunStatuses.Cancelled, run.Status));
            var projects = new ProjectStore(Path.Combine(directory, "data", "runs.db"));
            Assert.NotNull(projects.SetStatus(projectId, ProjectStatuses.Archived));
            var report = await File.ReadAllTextAsync(
                Path.Combine(directory, "out", "batch.json"));
            using var document = JsonDocument.Parse(report);
            Assert.Equal(3, document.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(1, document.RootElement.GetProperty("started").GetInt32());
            Assert.Equal(3, document.RootElement.GetProperty("failed").GetInt32());
            Assert.Equal(3, document.RootElement.GetProperty("runs").GetArrayLength());
            Assert.All(
                document.RootElement.GetProperty("runs").EnumerateArray(),
                run => Assert.Equal(
                    WorkflowRunStatuses.Cancelled,
                    run.GetProperty("status").GetString()));
            Assert.All(
                document.RootElement.GetProperty("runs").EnumerateArray(),
                run => Assert.False(run.TryGetProperty("started", out _)));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_cancel_during_report_keeps_a_completed_failure_counted()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                {
                  "id": "short-drama-episode",
                  "version": "1.0.0",
                  "inputs": {
                    "brief": {
                      "title": "Fail Episode",
                      "premise": "This one fails.",
                      "cast": [{ "name": "Mara Vance", "role": "Dispatcher" }],
                      "constraints": ["No supernatural explanation."],
                      "maxScenes": 1
                    },
                    "context": {
                      "characters": [{ "name": "Mara Vance", "reason": "Cast." }],
                      "locations": [{ "name": "Night desk", "reason": "Workplace." }],
                      "canon": [],
                      "priorEvents": [],
                      "summary": "Mara is alone."
                    }
                  }
                }
              ]
            }
            """);

        var cancellation = new CancellationTokenSource();
        try
        {
            var (command, projectId) = Command(directory, new FakeStepRuntime());
            using var output = new CancelOnTextWriter("step=", cancellation.Cancel);
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    OutPath: Path.Combine(directory, "out"),
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error,
                cancellation.Token);

            Assert.Equal(130, exit);
            var report = await File.ReadAllTextAsync(
                Path.Combine(directory, "out", "batch.json"));
            using var document = JsonDocument.Parse(report);
            Assert.Equal(1, document.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(1, document.RootElement.GetProperty("started").GetInt32());
            Assert.Equal(1, document.RootElement.GetProperty("failed").GetInt32());
            Assert.Equal(1, document.RootElement.GetProperty("runs").GetArrayLength());
            Assert.Equal(
                WorkflowRunStatuses.Failed,
                document.RootElement.GetProperty("runs")[0]
                    .GetProperty("status").GetString());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_cancel_during_report_still_writes_every_run()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "runs.json");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "runs": [
                { "id": "example-story", "version": "1.0.0", "inputs": { "request": { "title": "One", "premise": "A room." } } },
                { "id": "example-story", "version": "1.0.0", "inputs": { "request": { "title": "Two", "premise": "A room." } } }
              ]
            }
            """);

        var cancellation = new CancellationTokenSource();
        try
        {
            var (command, projectId) = Command(directory, new FakeStepRuntime());
            using var output = new CancelOnTextWriter("step=", cancellation.Cancel);
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    OutPath: Path.Combine(directory, "out"),
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error,
                cancellation.Token);

            Assert.Equal(130, exit);
            var store = new WorkflowRunStore(Path.Combine(directory, "data", "runs.db"));
            var runs = store.ListRuns();
            Assert.Equal(2, runs.Count);
            Assert.Contains(
                runs,
                run => run.Status == WorkflowRunStatuses.Succeeded);
            Assert.Contains(
                runs,
                run => run.Status == WorkflowRunStatuses.Cancelled);
            Assert.DoesNotContain(
                runs,
                run => run.Status == WorkflowRunStatuses.Queued);
            var report = await File.ReadAllTextAsync(
                Path.Combine(directory, "out", "batch.json"));
            using var document = JsonDocument.Parse(report);
            Assert.Equal(2, document.RootElement.GetProperty("total").GetInt32());
            var ids = document.RootElement.GetProperty("runs")
                .EnumerateArray()
                .Select(element => element.GetProperty("runId").GetString())
                .ToList();
            Assert.Equal(2, ids.Count);
            Assert.Equal(2, ids.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void StartBatch_stores_an_absolute_out_path_for_a_relative_root()
    {
        var directory = TemporaryDirectory();
        try
        {
            var dbPath = Path.Combine(directory, "data", "runs.db");
            var projects = new ProjectStore(dbPath);
            var project = projects.Create("Test project", null);
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var package = loader.Load(
                Path.Combine(RepositoryRoot(), "workflows", "example-story")).Package;
            Assert.NotNull(package);
            var service = new WorkflowRunService(
                new WorkflowRunStore(dbPath),
                loader,
                new FakeStepRuntime());
            var outPath = Path.Combine("relative-out", Guid.NewGuid().ToString("N"));
            var runId = Assert.Single(service.StartBatch(
                [
                    new WorkflowBatchStart(
                        package,
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                        {
                            ["request"] = JsonNode.Parse(
                                """{ "title": "One", "premise": "A room." }"""),
                        }),
                ],
                projectId: project.ProjectId,
                outRoot: outPath));

            var run = Assert.Single(service.Store.ListRuns());
            Assert.NotNull(run.OutPath);
            Assert.True(Path.IsPathFullyQualified(run.OutPath));
            Assert.EndsWith(
                Path.Combine(outPath, runId),
                run.OutPath,
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void TryStart_refuses_a_cancelled_run()
    {
        var directory = TemporaryDirectory();
        try
        {
            var dbPath = Path.Combine(directory, "data", "runs.db");
            var store = new WorkflowRunStore(dbPath);
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var package = loader.Load(
                Path.Combine(RepositoryRoot(), "workflows", "example-story")).Package;
            Assert.NotNull(package);
            store.CreateRun("run_cancelled", package, "{}", null, null);
            store.CreateRun("run_queued", package, "{}", null, null);
            Assert.True(store.TryCancelQueued("run_cancelled"));

            Assert.False(store.TryStart("run_cancelled", WorkflowRunStatuses.Queued));
            Assert.False(store.TryStart("run_cancelled", WorkflowRunStatuses.Cancelled));
            Assert.True(store.TryStart("run_queued", WorkflowRunStatuses.Queued));
            Assert.Equal(
                WorkflowRunStatuses.Cancelled,
                store.GetRun("run_cancelled")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Running,
                store.GetRun("run_queued")!.Status);
            Assert.DoesNotContain(
                store.GetEvents("run_cancelled"),
                item => item.Type == "run.started");
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void TryCancelQueued_leaves_running_and_terminal_runs_unchanged()
    {
        var directory = TemporaryDirectory();
        try
        {
            var dbPath = Path.Combine(directory, "data", "runs.db");
            var store = new WorkflowRunStore(dbPath);
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var package = loader.Load(
                Path.Combine(RepositoryRoot(), "workflows", "example-story")).Package;
            Assert.NotNull(package);
            store.CreateRun("run_queued", package, "{}", null, null);
            store.CreateRun("run_running", package, "{}", null, null);
            store.CreateRun("run_succeeded", package, "{}", null, null);
            store.Transition(
                "run_running",
                WorkflowRunStatuses.Running,
                null,
                "run.started");
            store.Transition(
                "run_succeeded",
                WorkflowRunStatuses.Succeeded,
                null,
                "run.succeeded");
            var service = new WorkflowRunService(store, loader, new FakeStepRuntime());

            Assert.True(service.TryCancelQueued("run_queued"));
            Assert.False(service.TryCancelQueued("run_running"));
            Assert.False(service.TryCancelQueued("run_succeeded"));
            Assert.Equal(
                WorkflowRunStatuses.Cancelled,
                store.GetRun("run_queued")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Running,
                store.GetRun("run_running")!.Status);
            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                store.GetRun("run_succeeded")!.Status);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void CreateRuns_rolls_back_when_a_later_insert_fails()
    {
        var directory = TemporaryDirectory();
        try
        {
            var dbPath = Path.Combine(directory, "data", "runs.db");
            var store = new WorkflowRunStore(dbPath);
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var package = loader.Load(
                Path.Combine(RepositoryRoot(), "workflows", "example-story")).Package;
            Assert.NotNull(package);
            var seed = new WorkflowRunSeed(
                "run_duplicate",
                package,
                "{}",
                null,
                null,
                null,
                null,
                null,
                null);

            Assert.Throws<SqliteException>(() => store.CreateRuns([seed, seed]));
            Assert.Empty(store.ListRuns());
            using var connection = new SqliteConnection($"Data Source={dbPath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM run_events;";
            Assert.Equal(0L, (long)command.ExecuteScalar()!);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Batch_rejects_an_episode_manifest()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "episodes.json");
        await File.WriteAllTextAsync(inputs, """
            { "episodes": [] }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var (command, projectId) = Command(directory, runtime);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    InputsPath: inputs,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                output,
                error);

            Assert.Equal(3, exit);
            Assert.Contains(
                "non-empty 'runs' array",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Empty(runtime.Requests);
        }
        finally
        {
            Delete(directory);
        }
    }

    private static void WritePendingPackage(string workflows)
    {
        var directory = Path.Combine(workflows, "pending-approval");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: pending-approval
            name: Pending approval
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
              - id: approval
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
            id: generated-text
            name: Generated text
            version: 1.0.0
            kind: text
            description: Generated text.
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
    }

    [Fact]
    public async Task Run_refuses_unknown_and_archived_projects()
    {
        var directory = TemporaryDirectory();
        var runtime = new FakeStepRuntime();
        var database = Path.Combine(directory, "data", "runs.db");
        var projects = new ProjectStore(database);
        var archived = projects.Create("Archived project", null);
        projects.SetStatus(archived.ProjectId, ProjectStatuses.Archived);

        try
        {
            foreach (var (projectId, expected) in new[]
            {
                ("project_missing", "was not found"),
                (archived.ProjectId, "is archived"),
            })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                var exit = await new WorkflowCommand(
                        Service(directory, runtime),
                        projects: projects)
                    .ExecuteAsync(
                        new WorkflowCommandArguments(
                            WorkflowAction.Run,
                            Path.Combine(RepositoryRoot(), "workflows"),
                            PackageId: "short-drama-episode",
                            PackageVersion: "1.0.0",
                            InputsPath: "missing.json",
                            DataDirectory: Path.Combine(directory, "data"),
                            ProjectId: projectId),
                        output,
                        error);

                Assert.Equal(3, exit);
                Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
            }

            Assert.Empty(new WorkflowRunStore(database).ListRuns());
        }
        finally
        {
            Delete(directory);
        }
    }

    private static (WorkflowCommand Command, string ProjectId) Command(
        string directory,
        IWorkflowStepRuntime runtime)
    {
        var projects = new ProjectStore(Path.Combine(directory, "data", "runs.db"));
        var project = projects.Create("Test project", null);
        return (
            new WorkflowCommand(Service(directory, runtime), projects: projects),
            project.ProjectId);
    }

    private static WorkflowRunService Service(string directory, IWorkflowStepRuntime runtime) =>
        new(
            new WorkflowRunStore(Path.Combine(directory, "data", "runs.db")),
            new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
            runtime);

    private sealed class CancelOnTextWriter : StringWriter
    {
        private readonly string _marker;
        private readonly Action _cancel;

        public CancelOnTextWriter(string marker, Action cancel)
        {
            _marker = marker;
            _cancel = cancel;
        }

        public override Task WriteLineAsync(string? value)
        {
            if (value?.Contains(_marker, StringComparison.Ordinal) == true)
            {
                _cancel();
            }

            return base.WriteLineAsync(value);
        }
    }

    private sealed class FakeStepRuntime : IWorkflowStepRuntime
    {
        public List<WorkflowStepRequest> Requests { get; } = [];

        public Action? BeforeExecute { get; init; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            BeforeExecute?.Invoke();
            Requests.Add(request);
            if (request.TypeId == "plan.generate")
            {
                if (request.Inputs["request"]?["title"]?.GetValue<string>() == "Fail Episode")
                {
                    return Task.FromResult(new WorkflowStepResponse(
                        "failed",
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                        ["The plan failed."]));
                }

                return Task.FromResult(new WorkflowStepResponse(
                    "succeeded",
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                    {
                        ["plan"] = JsonNode.Parse(
                            """
                            {
                              "title": "The Quiet Part",
                              "logline": "A dispatcher hears a voice from the past.",
                              "acts": [
                                {
                                  "id": "act-01",
                                  "summary": "The call arrives.",
                                  "scenes": [
                                    {
                                      "id": "scene-01",
                                      "objective": "Establish the night desk.",
                                      "beats": ["The switchboard rings."],
                                      "characterIds": ["mara-vance"],
                                      "locationIds": ["night-desk"],
                                      "props": ["switchboard"],
                                      "continuity": []
                                    }
                                  ]
                                }
                              ],
                              "continuity": ["The call stays unexplained."]
                            }
                            """),
                    },
                    [],
                    "fake",
                    "fake",
                    "req-test"));
            }

            if (request.TypeId == "text.generate")
            {
                return Task.FromResult(new WorkflowStepResponse(
                    "succeeded",
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                    {
                        ["text"] = JsonValue.Create("The switchboard hummed."),
                    },
                    [],
                    "fake",
                    "fake",
                    "req-test"));
            }

            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["result"] = JsonNode.Parse(
                        """
                        { "score": 4, "notes": "Clear and quiet.", "continuity": [] }
                        """),
                },
                [],
                "fake",
                "fake",
                "req-test"));
        }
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

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-workflow-run-{Guid.NewGuid():N}");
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
