using System.Text.Json.Nodes;
using StoryForge.App;
using StoryForge.Conductor.Workflows;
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
            var command = new WorkflowCommand(service);
            using var standardOutput = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    PackageId: "short-drama-episode",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data")),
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
            var exit = await new WorkflowCommand(Service(directory, runtime)).ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    PackageId: "short-drama-episode",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: null,
                    DataDirectory: Path.Combine(directory, "data")),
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
    public async Task Batch_continues_after_one_episode_fails()
    {
        var directory = TemporaryDirectory();
        var inputs = Path.Combine(directory, "episodes.json");
        var output = Path.Combine(directory, "out");
        await File.WriteAllTextAsync(
            inputs,
            """
            {
              "episodes": [
                {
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
                },
                {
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
              ]
            }
            """);

        var runtime = new FakeStepRuntime();
        try
        {
            var service = Service(directory, runtime);
            using var standardOutput = new StringWriter();
            using var standardError = new StringWriter();
            var exit = await new WorkflowCommand(service).ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Batch,
                    Path.Combine(RepositoryRoot(), "workflows"),
                    PackageId: "short-drama-episode",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data")),
                standardOutput,
                standardError);

            Assert.Equal(4, exit);
            Assert.Equal(4, runtime.Requests.Count);
            Assert.Contains("episode=1", standardOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("episode=2", standardOutput.ToString(), StringComparison.Ordinal);
            var batchPath = Path.Combine(output, "batch.json");
            var batch = await File.ReadAllTextAsync(batchPath);
            Assert.Contains("\"status\": \"succeeded\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"status\": \"failed\"", batch, StringComparison.Ordinal);
            Assert.Contains("\"failed\": 1", batch, StringComparison.Ordinal);
            var failedRun = service.Store.ListRuns().Single(run => run.Status == "failed");
            Assert.Empty(service.Store.ListArtifacts(failedRun.RunId));
        }
        finally
        {
            Delete(directory);
        }
    }

    private static WorkflowRunService Service(string directory, IWorkflowStepRuntime runtime) =>
        new(
            new WorkflowRunStore(Path.Combine(directory, "data", "runs.db")),
            new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
            runtime);

    private sealed class FakeStepRuntime : IWorkflowStepRuntime
    {
        public List<WorkflowStepRequest> Requests { get; } = [];

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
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
