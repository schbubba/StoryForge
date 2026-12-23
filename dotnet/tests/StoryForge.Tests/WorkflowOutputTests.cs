using System.Text.Json.Nodes;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>A declared workflow output marks the artifact of its step.</summary>
public sealed class WorkflowOutputTests
{
    [Fact]
    public async Task A_declared_workflow_output_marks_its_step_artifact()
    {
        var root = TemporaryDirectory();
        try
        {
            var packageRoot = Path.Combine(root, "episode");
            CopyDirectory(
                Path.Combine(RepositoryRoot(), "archive", "workflows", "short-drama-episode"),
                packageRoot);
            var manifest = Path.Combine(packageRoot, "workflow.yaml");
            var text = File.ReadAllText(manifest).Replace("\r\n", "\n");
            Assert.Contains("models:\n", text, StringComparison.Ordinal);
            text = text.Replace(
                "models:\n",
                "outputs:\n"
                + "  - name: draft\n"
                + "    model: models/episode-draft.yaml\n"
                + "    from: draft.text\n"
                + "models:\n",
                StringComparison.Ordinal);
            File.WriteAllText(manifest, text);

            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var loaded = loader.Load(packageRoot);
            Assert.True(
                loaded.IsValid,
                string.Join("; ", loaded.Diagnostics.Select(item => item.Message)));
            var output = Assert.Single(loaded.Package!.Outputs);
            Assert.Equal("draft.text", output.From);

            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.Create("Outputs", null);
            var runs = new WorkflowRunService(store, loader, new FakeRuntime());
            var api = new WorkflowRunApi(runs, loader, projects, autoRun: false);
            var runId = runs.Start(
                loaded.Package,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["brief"] = JsonNode.Parse(
                        """{ "title": "The Quiet Part", "premise": "A clerk finds a second ledger." }"""),
                    ["context"] = new JsonObject(),
                },
                projectId: project.ProjectId);

            await runs.ExecuteAsync(runId);

            Assert.True(
                store.GetRun(runId)!.Status == WorkflowRunStatuses.Succeeded,
                store.GetRun(runId)!.Error);
            var artifacts = api.Artifacts(runId)!;
            Assert.Equal(
                new[] { "draft" },
                artifacts.Single(artifact => artifact.StepId == "draft").Outputs);
            Assert.Empty(artifacts.Single(artifact => artifact.StepId == "outline").Outputs);
            Assert.Empty(artifacts.Single(artifact => artifact.StepId == "review").Outputs);
        }
        finally
        {
            Delete(root);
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
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-outputs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(
                file,
                Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(
                directory,
                Path.Combine(destination, Path.GetFileName(directory)));
        }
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

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = request.TypeId switch
                    {
                        "plan.generate" => JsonNode.Parse("""
                            {
                              "title": "The Quiet Part",
                              "logline": "A clerk finds a second ledger.",
                              "acts": [
                                {
                                  "id": "act-1",
                                  "summary": "The clerk opens the drawer.",
                                  "scenes": [
                                    {
                                      "id": "scene-1",
                                      "objective": "Find the ledger.",
                                      "beats": ["She opens the drawer."]
                                    }
                                  ]
                                }
                              ]
                            }
                            """),
                        "text.review" => JsonNode.Parse(
                            """{"score":3,"notes":"Good."}"""),
                        _ => JsonValue.Create("The switchboard hummed."),
                    },
                },
                []));
    }
}
