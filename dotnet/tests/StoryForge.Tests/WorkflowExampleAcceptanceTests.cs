using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using StoryForge.App;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Deterministic full-run acceptance for the non-media shipped packages that
/// do not have a dedicated command test. The fake runtime returns values that
/// satisfy each declared model, so the test covers input mapping, model
/// validation, output artifacts, approval and final run state without a
/// provider or network.
/// </summary>
public sealed class WorkflowExampleAcceptanceTests
{
    private static readonly WorkflowPackageLoader Loader =
        new(WorkflowStepTypeCatalog.Platform);

    [Fact]
    public async Task Evaluate_retry_example_runs_end_to_end_with_deterministic_runtime()
    {
        var directory = TemporaryDirectory();
        try
        {
            var inputs = Path.Combine(directory, "inputs.json");
            await File.WriteAllTextAsync(
                inputs,
                """{ "request": { "prompt": "Describe a short onboarding checklist." } }""");
            var package = LoadPackage("evaluate-retry-example");
            var runtime = new ModelShapeRuntime(package);
            var (command, service, projectId) = Setup(directory, runtime);
            var output = Path.Combine(directory, "out");

            using var standardOutput = new StringWriter();
            using var standardError = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    TestWorkflowPackages.DefaultDirectory,
                    PackageId: "evaluate-retry-example",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                standardOutput,
                standardError);

            Assert.Equal(0, exit);
            Assert.Contains(
                "\"status\": \"succeeded\"",
                await File.ReadAllTextAsync(Path.Combine(output, "run.json")),
                StringComparison.Ordinal);
            var runId = RunId(standardOutput.ToString());
            var artifacts = service.Store.ListArtifacts(runId);
            Assert.Contains(artifacts, artifact => artifact.StepId == "draft");
            Assert.Equal(
                "evaluate-retry-example",
                service.Store.GetRun(runId)!.WorkflowId);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Workflow_idea_research_runs_end_to_end_with_deterministic_runtime()
    {
        var directory = TemporaryDirectory();
        try
        {
            var inputs = Path.Combine(
                TestWorkflowPackages.DefaultDirectory,
                "workflow-idea-research",
                "examples",
                "brief.json");
            var package = LoadPackage("workflow-idea-research");
            var runtime = new ModelShapeRuntime(package);
            var (command, service, projectId) = Setup(directory, runtime);
            var output = Path.Combine(directory, "out");

            using var standardOutput = new StringWriter();
            using var standardError = new StringWriter();
            var exit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    TestWorkflowPackages.DefaultDirectory,
                    PackageId: "workflow-idea-research",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: Path.Combine(directory, "data"),
                    ProjectId: projectId),
                standardOutput,
                standardError);

            Assert.Equal(0, exit);
            Assert.Contains(
                "\"status\": \"succeeded\"",
                await File.ReadAllTextAsync(Path.Combine(output, "run.json")),
                StringComparison.Ordinal);
            var runId = RunId(standardOutput.ToString());
            var artifacts = service.Store.ListArtifacts(runId);
            Assert.Contains(artifacts, artifact => artifact.StepId == "report");
            Assert.Contains(artifacts, artifact => artifact.StepId == "dossier");
            Assert.Contains(
                runtime.Requests,
                request => request.TypeId == "text.review" && request.StepId == "review");
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Freelancer_onboarding_kit_runs_to_approval_and_finishes_bundle_with_deterministic_runtime()
    {
        var directory = TemporaryDirectory();
        try
        {
            var inputs = Path.Combine(
                TestWorkflowPackages.DefaultDirectory,
                "freelancer-onboarding-kit",
                "examples",
                "brief.json");
            var package = LoadPackage("freelancer-onboarding-kit");
            var runtime = new ModelShapeRuntime(package);
            var (command, service, projectId) = Setup(directory, runtime);
            var output = Path.Combine(directory, "out");
            var data = Path.Combine(directory, "data");

            using var runOutput = new StringWriter();
            using var runError = new StringWriter();
            var runExit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Run,
                    TestWorkflowPackages.DefaultDirectory,
                    PackageId: "freelancer-onboarding-kit",
                    PackageVersion: "1.0.0",
                    InputsPath: inputs,
                    OutPath: output,
                    DataDirectory: data,
                    ProjectId: projectId),
                runOutput,
                runError);

            Assert.True(
                runExit == 0,
                $"Run failed with exit {runExit}: {runError}\n{runOutput}");
            Assert.Contains(
                "\"status\": \"waiting_for_approval\"",
                await File.ReadAllTextAsync(Path.Combine(output, "run.json")),
                StringComparison.Ordinal);
            var runId = RunId(runOutput.ToString());
            Assert.Null(service.Store.GetApproval(runId, "approval"));

            using var approveOutput = new StringWriter();
            using var approveError = new StringWriter();
            var approveExit = await command.ExecuteAsync(
                new WorkflowCommandArguments(
                    WorkflowAction.Approve,
                    RunId: runId,
                    StepId: "approval",
                    Decision: "approved",
                    Actor: "owner",
                    DataDirectory: data),
                approveOutput,
                approveError);

            Assert.Equal(0, approveExit);
            var finished = await File.ReadAllTextAsync(Path.Combine(output, "run.json"));
            Assert.Contains("\"status\": \"succeeded\"", finished, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "waiting_for_approval",
                finished,
                StringComparison.Ordinal);
            var artifacts = service.Store.ListArtifacts(runId);
            var bundle = Assert.Single(
                artifacts,
                artifact => artifact.StepId == "bundle"
                    && artifact.MediaType == "application/zip");
            Assert.True(bundle.ByteLength > 0);
            Assert.Contains(
                runtime.Requests,
                request => request.TypeId == "bundle.package" && request.StepId == "bundle");
        }
        finally
        {
            Delete(directory);
        }
    }

    private static WorkflowPackage LoadPackage(string packageId)
    {
        var result = Loader.Load(
            Path.Combine(TestWorkflowPackages.DefaultDirectory, packageId));
        Assert.True(result.IsValid, Describe(result.Diagnostics));
        return result.Package!;
    }

    private static (WorkflowCommand Command, WorkflowRunService Service, string ProjectId) Setup(
        string directory,
        IWorkflowStepRuntime runtime)
    {
        var database = Path.Combine(directory, "data", "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var project = projects.Create("Acceptance project", null);
        var service = new WorkflowRunService(
            store,
            Loader,
            runtime);

        return (
            new WorkflowCommand(service, projects: projects),
            service,
            project.ProjectId);
    }

    private static string RunId(string output) =>
        output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .First(line => line.StartsWith("run=", StringComparison.Ordinal))[4..]
            .Trim();

    private static string Describe(IEnumerable<WorkflowDiagnostic> diagnostics) =>
        string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message));

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-example-acceptance-{Guid.NewGuid():N}");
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

    private sealed class ModelShapeRuntime : IWorkflowStepRuntime, IWorkflowArtifactReader
    {
        private readonly WorkflowPackage _package;
        private readonly Dictionary<string, WorkflowModelDefinition> _models;
        private readonly Dictionary<string, WorkflowArtifactContent> _artifacts =
            new(StringComparer.Ordinal);

        public ModelShapeRuntime(WorkflowPackage package)
        {
            _package = package;
            _models = package.Models.ToDictionary(
                model => model.SourcePath,
                StringComparer.Ordinal);
        }

        public List<WorkflowStepRequest> Requests { get; } = [];

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (request.TypeId == "evaluate")
            {
                var evaluation = new WorkflowEvaluationResult(
                    "deterministic",
                    true,
                    "All conditions passed.",
                    []);
                return Task.FromResult(new WorkflowStepResponse(
                    WorkflowRunStatuses.Succeeded,
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                    [],
                    Evaluation: evaluation));
            }

            var step = _package.Steps.Single(candidate => candidate.Id == request.StepId);
            var outputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var output in step.Outputs)
            {
                outputs[output.Name] = SampleModel(_models[output.ModelPath]);
            }

            return Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                outputs,
                [],
                "fake",
                "fake",
                "req-test"));
        }

        public Task<WorkflowArtifactContent> ReadAsync(
            string artifactId,
            CancellationToken cancellationToken = default)
        {
            if (_artifacts.TryGetValue(artifactId, out var content))
            {
                return Task.FromResult(content);
            }

            throw new WorkflowArtifactReadException(
                $"No deterministic artifact '{artifactId}' was staged.");
        }

        private JsonNode? SampleModel(WorkflowModelDefinition model)
        {
            switch (model.Kind)
            {
                case WorkflowDataKind.Text:
                    return JsonValue.Create($"Deterministic {model.Id} text.");
                case WorkflowDataKind.Binary:
                    return SampleBinary(model);
                default:
                    var value = new JsonObject();
                    foreach (var field in model.Fields.Where(field => field.Required))
                    {
                        value[field.Name] = SampleField(field);
                    }

                    return value;
            }
        }

        private JsonNode SampleBinary(WorkflowModelDefinition model)
        {
            var mediaType = model.Id == "bundle-asset"
                ? "application/zip"
                : "application/octet-stream";
            var bytes = Encoding.UTF8.GetBytes($"deterministic-{model.Id}");
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            _artifacts[hash] = new WorkflowArtifactContent(bytes, mediaType);
            return new JsonObject
            {
                ["artifactId"] = hash,
                ["sha256"] = hash,
                ["mediaType"] = mediaType,
                ["path"] = $"runtime/{hash}",
                ["byteLength"] = bytes.LongLength,
            };
        }

        private JsonNode? SampleField(WorkflowModelField field) =>
            field.Type switch
            {
                WorkflowFieldType.String => SampleString(field),
                WorkflowFieldType.Integer => SampleInteger(field),
                WorkflowFieldType.Number => SampleNumber(field),
                WorkflowFieldType.Boolean => JsonValue.Create(true),
                WorkflowFieldType.Array => SampleArray(field),
                WorkflowFieldType.Object => new JsonObject(),
                WorkflowFieldType.Reference when field.Reference is not null =>
                    SampleModel(_models[field.Reference]),
                _ => null,
            };

        private static JsonValue SampleString(WorkflowModelField field)
        {
            var pattern = field.Constraints.TryGetValue("pattern", out var configured)
                ? configured
                : string.Empty;
            var value = pattern switch
            {
                var item when item.Contains("approved", StringComparison.Ordinal) => "approved",
                var item when item.Contains("small", StringComparison.Ordinal) => "small",
                var item when item.StartsWith("^#", StringComparison.Ordinal) => "#112233",
                var item when item.Contains("[a-z0-9]", StringComparison.Ordinal) => "sample-1",
                _ => "sample-1",
            };

            if (TryLimit(field, "min-length", out var minimum) && value.Length < minimum)
            {
                value = value.PadRight((int)minimum, 'x');
            }

            if (TryLimit(field, "max-length", out var maximum) && value.Length > maximum)
            {
                value = value[..(int)maximum];
            }

            return JsonValue.Create(value);
        }

        private static JsonNode SampleInteger(WorkflowModelField field)
        {
            if (TryLimit(field, "maximum", out var maximum))
            {
                return NumberNode((int)maximum);
            }

            return NumberNode(
                TryLimit(field, "minimum", out var minimum) ? (int)minimum : 1);
        }

        private static JsonNode SampleNumber(WorkflowModelField field)
        {
            if (TryLimit(field, "maximum", out var maximum))
            {
                return NumberNode(maximum);
            }

            return NumberNode(
                TryLimit(field, "minimum", out var minimum) ? minimum : 1.0);
        }

        private static JsonNode NumberNode(double value) =>
            JsonNode.Parse(
                value.ToString("R", CultureInfo.InvariantCulture))!;

        private JsonArray SampleArray(WorkflowModelField field)
        {
            var item = field.Items;
            if (item is null)
            {
                return [];
            }

            var count = TryLimit(field, "min-items", out var minimum)
                ? Math.Max(1, (int)minimum)
                : 1;
            var result = new JsonArray();
            for (var index = 0; index < count; index++)
            {
                result.Add(item.Type switch
                {
                    WorkflowFieldType.String => JsonValue.Create("sample-1"),
                    WorkflowFieldType.Integer => NumberNode(1),
                    WorkflowFieldType.Number => NumberNode(1),
                    WorkflowFieldType.Boolean => JsonValue.Create(true),
                    WorkflowFieldType.Reference when item.Reference is not null =>
                        SampleModel(_models[item.Reference])?.DeepClone(),
                    _ => new JsonObject(),
                });
            }

            return result;
        }

        private static bool TryLimit(
            WorkflowModelField field,
            string name,
            out double value)
        {
            value = 0;
            return field.Constraints.TryGetValue(name, out var text)
                && double.TryParse(
                    text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out value);
        }
    }
}
