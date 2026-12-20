using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Output schema delivery, foreach.apply validation and the runtime request
/// contract for the new validation and resilience features.
/// </summary>
public sealed class WorkflowValidationResilienceTests
{
    private static readonly WorkflowPackageLoader Loader =
        new(WorkflowStepTypeCatalog.Platform);

    [Fact]
    public void Schema_builder_describes_nested_package_models()
    {
        var idea = new WorkflowModelDefinition(
            "idea",
            "Idea",
            "1.0.0",
            WorkflowDataKind.Object,
            "One idea.",
            "models/idea.yaml",
            [
                new WorkflowModelField(
                    "title",
                    WorkflowFieldType.String,
                    true,
                    "The title.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["max-length"] = "80",
                        ["pattern"] = "^[A-Z]",
                    }),
                new WorkflowModelField(
                    "score",
                    WorkflowFieldType.Integer,
                    true,
                    "The score.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["minimum"] = "1",
                        ["maximum"] = "5",
                    }),
            ]);
        var set = new WorkflowModelDefinition(
            "idea-set",
            "Idea set",
            "1.0.0",
            WorkflowDataKind.Object,
            "A set of ideas.",
            "models/idea-set.yaml",
            [
                new WorkflowModelField(
                    "ideas",
                    WorkflowFieldType.Array,
                    true,
                    "The ideas.",
                    null,
                    new WorkflowArrayItem(WorkflowFieldType.Reference, "models/idea.yaml"),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["min-items"] = "1",
                    }),
                new WorkflowModelField(
                    "notes",
                    WorkflowFieldType.String,
                    false,
                    "Optional notes.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
            ]);
        var models = new Dictionary<string, WorkflowModelDefinition>(StringComparer.Ordinal)
        {
            ["models/idea.yaml"] = idea,
            ["models/idea-set.yaml"] = set,
        };

        var schema = WorkflowJsonSchemaBuilder.Build(set, models);

        Assert.Equal("object", schema["type"]!.GetValue<string>());
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(
            ["ideas"],
            schema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        var ideas = schema["properties"]!["ideas"]!.AsObject();
        Assert.Equal("array", ideas["type"]!.GetValue<string>());
        Assert.Equal(1, ideas["minItems"]!.GetValue<long>());
        var item = ideas["items"]!.AsObject();
        Assert.Equal("object", item["type"]!.GetValue<string>());
        var title = item["properties"]!["title"]!.AsObject();
        Assert.Equal(80, title["maxLength"]!.GetValue<long>());
        Assert.Equal("^[A-Z]", title["pattern"]!.GetValue<string>());
        Assert.Equal("The title.", title["description"]!.GetValue<string>());
        Assert.Equal("One idea.", item["description"]!.GetValue<string>());
        var score = item["properties"]!["score"]!.AsObject();
        Assert.Equal(1, score["minimum"]!.GetValue<long>());
        Assert.Equal(5, score["maximum"]!.GetValue<long>());
        Assert.False(item["properties"]!.AsObject().ContainsKey("missing"));
    }

    [Fact]
    public void Api_schema_builder_describes_inputs_outputs_and_kinds()
    {
        var cast = new WorkflowModelDefinition(
            "cast-member",
            "Cast member",
            "1.0.0",
            WorkflowDataKind.Object,
            "One cast member.",
            "models/cast.yaml",
            [
                new WorkflowModelField(
                    "name",
                    WorkflowFieldType.String,
                    true,
                    null,
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
                new WorkflowModelField(
                    "active",
                    WorkflowFieldType.Boolean,
                    true,
                    "Whether the member is active.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
            ]);
        var brief = new WorkflowModelDefinition(
            "brief",
            "Brief",
            "1.0.0",
            WorkflowDataKind.Object,
            "The brief model.",
            "models/brief.yaml",
            [
                new WorkflowModelField(
                    "title",
                    WorkflowFieldType.String,
                    true,
                    "The title.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["min-length"] = "2",
                        ["max-length"] = "80",
                        ["pattern"] = "^[A-Z]",
                    }),
                new WorkflowModelField(
                    "rating",
                    WorkflowFieldType.Number,
                    true,
                    "The rating.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["minimum"] = "0.5",
                        ["maximum"] = "10",
                    }),
                new WorkflowModelField(
                    "draft",
                    WorkflowFieldType.Boolean,
                    false,
                    "Whether this is a draft.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
                new WorkflowModelField(
                    "tags",
                    WorkflowFieldType.Array,
                    true,
                    "The tags.",
                    null,
                    new WorkflowArrayItem(WorkflowFieldType.String, null),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["min-items"] = "1",
                        ["max-items"] = "5",
                    }),
                new WorkflowModelField(
                    "cast",
                    WorkflowFieldType.Array,
                    false,
                    "The cast.",
                    null,
                    new WorkflowArrayItem(WorkflowFieldType.Reference, "models/cast.yaml"),
                    new Dictionary<string, string>(StringComparer.Ordinal)),
                new WorkflowModelField(
                    "narrator",
                    WorkflowFieldType.Reference,
                    false,
                    "Optional narrator.",
                    "models/cast.yaml",
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
            ]);
        var note = new WorkflowModelDefinition(
            "note",
            "Note",
            "1.0.0",
            WorkflowDataKind.Text,
            "A note model.",
            "models/note.yaml",
            []);
        var asset = new WorkflowModelDefinition(
            "asset",
            "Asset",
            "1.0.0",
            WorkflowDataKind.Binary,
            "An asset model.",
            "models/asset.yaml",
            []);
        var result = new WorkflowModelDefinition(
            "result",
            "Result",
            "1.0.0",
            WorkflowDataKind.Object,
            "A result model.",
            "models/result.yaml",
            [
                new WorkflowModelField(
                    "done",
                    WorkflowFieldType.Boolean,
                    true,
                    "Whether the work finished.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
            ]);
        var package = new WorkflowPackage(
            ".",
            "storyforge.workflow/v2",
            "schema-test",
            "Schema test",
            "1.0.0",
            "A package for schema tests.",
            "storyforge.workflow-runtime/v1",
            [],
            [
                new WorkflowInputDefinition("brief", "models/brief.yaml", true, "The brief."),
                new WorkflowInputDefinition("note", "models/note.yaml", false, "Optional note."),
                new WorkflowInputDefinition("asset", "models/asset.yaml", false, null),
            ],
            [
                new WorkflowOutputDefinition("report", "models/note.yaml", "write.text"),
                new WorkflowOutputDefinition("data", "models/result.yaml", "write.result"),
            ],
            [brief, cast, note, asset, result],
            [],
            new Dictionary<string, string>(StringComparer.Ordinal));

        var inputs = WorkflowJsonSchemaBuilder.BuildInputs(package);

        Assert.Equal("object", inputs["type"]!.GetValue<string>());
        Assert.False(inputs["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(
            ["brief"],
            inputs["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        var inputProperties = inputs["properties"]!.AsObject();
        Assert.Equal(
            ["brief", "note", "asset"],
            inputProperties.Select(pair => pair.Key).ToArray());
        var briefSchema = inputProperties["brief"]!.AsObject();
        Assert.Equal("The brief.", briefSchema["description"]!.GetValue<string>());
        Assert.Equal(
            ["title", "rating", "tags"],
            briefSchema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        var briefProperties = briefSchema["properties"]!.AsObject();
        var titleSchema = briefProperties["title"]!.AsObject();
        Assert.Equal("string", titleSchema["type"]!.GetValue<string>());
        Assert.Equal(2, titleSchema["minLength"]!.GetValue<long>());
        Assert.Equal(80, titleSchema["maxLength"]!.GetValue<long>());
        Assert.Equal("^[A-Z]", titleSchema["pattern"]!.GetValue<string>());
        Assert.Equal("The title.", titleSchema["description"]!.GetValue<string>());
        var ratingSchema = briefProperties["rating"]!.AsObject();
        Assert.Equal("number", ratingSchema["type"]!.GetValue<string>());
        Assert.Equal(0.5, ratingSchema["minimum"]!.GetValue<double>());
        Assert.Equal(10, ratingSchema["maximum"]!.GetValue<long>());
        Assert.Equal("boolean", briefProperties["draft"]!["type"]!.GetValue<string>());
        var tagsSchema = briefProperties["tags"]!.AsObject();
        Assert.Equal("array", tagsSchema["type"]!.GetValue<string>());
        Assert.Equal(1, tagsSchema["minItems"]!.GetValue<long>());
        Assert.Equal(5, tagsSchema["maxItems"]!.GetValue<long>());
        Assert.Equal("string", tagsSchema["items"]!["type"]!.GetValue<string>());
        var castItem = briefProperties["cast"]!["items"]!.AsObject();
        Assert.Equal("object", castItem["type"]!.GetValue<string>());
        Assert.Equal("One cast member.", castItem["description"]!.GetValue<string>());
        Assert.False(castItem["properties"]!["name"]!.AsObject().ContainsKey("description"));
        Assert.Equal(
            "Whether the member is active.",
            castItem["properties"]!["active"]!["description"]!.GetValue<string>());
        var narrator = briefProperties["narrator"]!.AsObject();
        Assert.Equal("Optional narrator.", narrator["description"]!.GetValue<string>());
        Assert.Equal(
            "Whether the member is active.",
            narrator["properties"]!["active"]!["description"]!.GetValue<string>());
        var noteSchema = inputProperties["note"]!.AsObject();
        Assert.Equal("string", noteSchema["type"]!.GetValue<string>());
        Assert.Equal("Optional note.", noteSchema["description"]!.GetValue<string>());
        var assetSchema = inputProperties["asset"]!.AsObject();
        Assert.Equal("object", assetSchema["type"]!.GetValue<string>());
        Assert.Equal("An asset model.", assetSchema["description"]!.GetValue<string>());
        Assert.Equal(
            ["artifactId", "mediaType", "path", "sha256", "byteLength"],
            assetSchema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal(
            "^[0-9a-f]{64}$",
            assetSchema["properties"]!["sha256"]!["pattern"]!.GetValue<string>());
        Assert.Equal(1, assetSchema["properties"]!["byteLength"]!["minimum"]!.GetValue<int>());

        var outputs = WorkflowJsonSchemaBuilder.BuildOutputs(package);

        Assert.Equal("object", outputs["type"]!.GetValue<string>());
        Assert.Equal(
            ["report", "data"],
            outputs["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal(
            ["report", "data"],
            outputs["properties"]!.AsObject().Select(pair => pair.Key).ToArray());
        Assert.Equal(
            "string",
            outputs["properties"]!["report"]!["type"]!.GetValue<string>());
        Assert.Equal(
            "boolean",
            outputs["properties"]!["data"]!["properties"]!["done"]!["type"]!.GetValue<string>());

        var withoutOutputs = package with { Outputs = [] };
        Assert.Empty(WorkflowJsonSchemaBuilder.BuildOutputs(withoutOutputs));
    }

    [Fact]
    public async Task Runtime_client_sends_the_output_schema()
    {
        const string responseJson = """
            {"status":"succeeded","outputs":{},"diagnostics":[]}
            """;
        var handler = new CapturingHandler(responseJson);
        using var http = new HttpClient(handler);
        using var client = new WorkflowStepRuntimeClient(
            new Uri("http://localhost"),
            httpClient: http);
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["title"] = new JsonObject { ["type"] = "string" },
            },
            ["required"] = new JsonArray("title"),
        };
        var request = new WorkflowStepRequest(
            "run_1",
            "schema-test",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
            "text",
            OutputSchema: schema);

        await client.ExecuteAsync(request);

        Assert.NotNull(handler.RequestBody);
        using var body = JsonDocument.Parse(handler.RequestBody!);
        var sent = body.RootElement.GetProperty("output_schema");
        Assert.Equal("object", sent.GetProperty("type").GetString());
        Assert.Equal(
            "title",
            sent.GetProperty("required")[0].GetString());
    }

    [Fact]
    public void Foreach_apply_package_loads_and_rejects_bad_configuration()
    {
        var root = TemporaryDirectory();
        try
        {
            WritePackage(root, "template", "template: \"{{item.title}}\"");
            var loaded = Loader.Load(root);
            Assert.True(loaded.IsValid, Describe(loaded.Diagnostics));
            var package = loaded.Package!;
            var step = Assert.Single(package.Steps);
            var session = new WorkflowRunSession(
                package,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["brief"] = JsonNode.Parse("""{"title":"Hi"}"""),
                });
            Assert.Empty(session.Diagnostics);
            var request = session.CreateRequest(step, "run_1", null, null);
            Assert.Null(request.OutputSchema);

            WritePackage(root, "select", "fields: \"\"");
            var missingFields = Loader.Load(root);
            Assert.Contains(
                missingFields.Diagnostics,
                diagnostic => diagnostic.Message.Contains(
                    "configuration 'fields' is required",
                    StringComparison.Ordinal));

            WritePackage(root, "map", "template: \"x\"");
            var badOperation = Loader.Load(root);
            Assert.Contains(
                badOperation.Diagnostics,
                diagnostic => diagnostic.Message.Contains(
                    "must be 'select' or 'template'",
                    StringComparison.Ordinal));

            WritePackage(root, "template", "template: \"{{items}}\"");
            var badPlaceholder = Loader.Load(root);
            Assert.Contains(
                badPlaceholder.Diagnostics,
                diagnostic => diagnostic.Message.Contains(
                    "template placeholder '{{items}}'",
                    StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Model_evaluation_root_error_keeps_the_whole_source_value()
    {
        var model = new WorkflowModelDefinition(
            "text-model",
            "Text model",
            "1.0.0",
            WorkflowDataKind.Text,
            "A text model.",
            "models/source.yaml",
            []);
        var step = new WorkflowStepDefinition(
            "quality",
            "evaluate",
            "1.0.0",
            "Validate the source.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["model"] = "models/source.yaml",
            },
            [new WorkflowStepInput("source", "models/source.yaml", "draft.plan")],
            [],
            ["draft"],
            new Dictionary<string, string>(StringComparer.Ordinal),
            null);
        var package = new WorkflowPackage(
            ".",
            "storyforge.workflow/v2",
            "root-test",
            "Root test",
            "1.0.0",
            "A package for a root validation error.",
            "storyforge.workflow-runtime/v1",
            ["evaluation@1.0.0"],
            [],
            [],
            [model],
            [step],
            new Dictionary<string, string>(StringComparer.Ordinal));
        var request = new WorkflowStepRequest(
            "run_1",
            "root-test",
            "1.0.0",
            "quality",
            "evaluate",
            "1.0.0",
            step.Configuration,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["source"] = JsonNode.Parse("""{"source":"property"}"""),
            },
            "evaluation");

        var response = WorkflowModelEvaluator.Evaluate(package, step, request);
        var condition = Assert.Single(response.Evaluation!.Conditions);
        Assert.Equal("source", condition.Field);
        var actual = Assert.IsType<JsonObject>(condition.Actual);
        Assert.Equal("property", actual["source"]!.GetValue<string>());
    }

    [Fact]
    public void Value_validator_keeps_empty_path_distinct_from_value_field()
    {
        var model = new WorkflowModelDefinition(
            "value-model",
            "Value model",
            "1.0.0",
            WorkflowDataKind.Object,
            "A model with a value field.",
            "models/value.yaml",
            [
                new WorkflowModelField(
                    "value",
                    WorkflowFieldType.String,
                    true,
                    "The value.",
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)),
            ]);
        var models = new Dictionary<string, WorkflowModelDefinition>(StringComparer.Ordinal)
        {
            ["models/value.yaml"] = model,
        };

        var fieldErrors = WorkflowValueValidator.ValidateDetailed(
            model,
            JsonNode.Parse("""{"value":7}""")!,
            models);
        var fieldError = Assert.Single(fieldErrors);
        Assert.Equal("value", fieldError.Path);
        Assert.Equal("must be a string.", fieldError.Rule);

        var rootErrors = WorkflowValueValidator.ValidateDetailed(
            model,
            JsonNode.Parse("[]")!,
            models);
        var rootError = Assert.Single(rootErrors);
        Assert.Equal(string.Empty, rootError.Path);
        Assert.StartsWith("value must be an object.", rootError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Model_validation_reports_constraints_and_exhausts_retries()
    {
        var root = TemporaryDirectory();
        try
        {
            var packageRoot = Path.Combine(root, "package");
            WriteModelValidationPackage(packageRoot, includeConditionalConsumer: false);
            var loaded = Loader.Load(packageRoot);
            Assert.True(loaded.IsValid, Describe(loaded.Diagnostics));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var invalid = JsonNode.Parse(
                """{"title":"Too long title","ideas":[{"title":"lowercase","effort":7}]}""")!;
            var runtime = new DelegateRuntime(request => new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = invalid.DeepClone(),
                },
                []));
            var service = new WorkflowRunService(store, Loader, runtime);
            var runId = service.Start(
                loaded.Package!,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["brief"] = JsonNode.Parse("""{"prompt":"x"}"""),
                },
                projectId: "project_test");

            await service.ExecuteAsync(runId);

            var run = store.GetRun(runId)!;
            Assert.Equal(WorkflowRunStatuses.Failed, run.Status);
            Assert.Contains("(maxRetries 1)", run.Error, StringComparison.Ordinal);
            Assert.Contains(
                "'title' must be at most 5 characters.",
                run.Error,
                StringComparison.Ordinal);
            Assert.Contains(
                "'ideas[0].title' does not match pattern '^[A-Z]'.",
                run.Error,
                StringComparison.Ordinal);
            Assert.Contains(
                "'ideas[0].effort' must be a string.",
                run.Error,
                StringComparison.Ordinal);
            var draftRequests = runtime.Requests
                .Where(request => request.StepId == "draft")
                .ToArray();
            Assert.Equal(2, draftRequests.Length);
            Assert.NotNull(draftRequests[0].OutputSchema);
            Assert.True(
                draftRequests[0].OutputSchema!["properties"]!.AsObject().ContainsKey("ideas"));
            Assert.NotNull(draftRequests[1].Feedback);
            Assert.Equal(3, draftRequests[1].Feedback!.Conditions.Count);
            var titleCondition = draftRequests[1].Feedback!.Conditions
                .Single(condition => condition.Field == "title");
            Assert.Equal(
                "must be at most 5 characters.",
                titleCondition.Expected!.GetValue<string>());
            Assert.Equal("Too long title", titleCondition.Actual!.GetValue<string>());
            Assert.DoesNotContain(runtime.Requests, request => request.StepId == "quality");
            Assert.Equal(
                2,
                store.GetStepAttempts(runId).Count(attempt => attempt.StepId == "quality"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Model_validation_checks_when_condition_dependencies()
    {
        var root = TemporaryDirectory();
        try
        {
            WriteModelValidationPackage(root, includeConditionalConsumer: true);
            var result = Loader.Load(root);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Message.Contains(
                    "step 'other' reads 'draft.plan' but does not depend on evaluate step 'quality'",
                    StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Model_validation_step_cannot_be_skipped_by_when()
    {
        var root = TemporaryDirectory();
        try
        {
            WriteModelValidationPackage(
                root,
                includeConditionalConsumer: false,
                includeEvaluateWhen: true);
            var result = Loader.Load(root);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Message.Contains(
                    "model validation step cannot use 'when'",
                    StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    private static void WriteModelValidationPackage(
        string root,
        bool includeConditionalConsumer,
        bool includeEvaluateWhen = false)
    {
        var models = Path.Combine(root, "models");
        Directory.CreateDirectory(models);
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
            Path.Combine(models, "idea.yaml"),
            """
            schema: storyforge.data-model/v1
            id: idea
            name: Idea
            version: 1.0.0
            kind: object
            description: One idea.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
                constraints:
                  min-length: 2
                  max-length: 10
                  pattern: '^[A-Z]'
              - name: effort
                type: string
                required: true
                description: The effort.
            """);
        File.WriteAllText(
            Path.Combine(models, "idea-set.yaml"),
            """
            schema: storyforge.data-model/v1
            id: idea-set
            name: Idea set
            version: 1.0.0
            kind: object
            description: A set of ideas.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
                constraints:
                  max-length: 5
              - name: ideas
                type: array
                required: true
                description: The ideas.
                constraints:
                  min-items: 1
                  max-items: 2
                items:
                  model: models/idea.yaml
            """);
        var other = includeConditionalConsumer
            ? """
              - id: other
                uses: plan.generate@1.0.0
                description: Conditional consumer without the evaluate dependency.
                depends-on:
                  - draft
                when: "draft.plan.title != 'x'"
                config:
                  instruction: Write another note.
                  template: "x"
                  format: json
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: plan
                    model: models/idea-set.yaml
            """
            : string.Empty;
        var manifest = """
            schema: storyforge.workflow/v2
            id: model-validation-test
            name: Model validation test
            version: 1.0.0
            description: A package for model validation tests.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - evaluation@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/idea.yaml
              - path: models/idea-set.yaml
            steps:
              - id: draft
                uses: plan.generate@1.0.0
                description: Write an idea set.
                config:
                  instruction: Write an idea set.
                  template: "Write {{request}}"
                  format: json
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: plan
                    model: models/idea-set.yaml
              - id: quality
                uses: evaluate@1.0.0
                description: Validate the idea set and retry the draft.
                depends-on:
                  - draft
                config:
                  model: models/idea-set.yaml
                  retryStep: draft
                  maxRetries: "1"
                inputs:
                  - name: source
                    model: models/idea-set.yaml
                    from: draft.plan
            __OTHER__
            """;
        // Normalize source line endings before the LF-based replacement below.
        manifest = manifest.ReplaceLineEndings("\n");
        if (includeEvaluateWhen)
        {
            manifest = manifest.Replace(
                "    description: Validate the idea set and retry the draft.\n",
                "    description: Validate the idea set and retry the draft.\n"
                + "    when: \"draft.plan.title != 'x'\"\n",
                StringComparison.Ordinal);
        }

        File.WriteAllText(
            Path.Combine(root, "workflow.yaml"),
            manifest.Replace("__OTHER__", other, StringComparison.Ordinal));
    }

    private static void WritePackage(string root, string operation, string configLine)
    {
        var models = Path.Combine(root, "models");
        Directory.CreateDirectory(models);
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
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(models, "result-item.yaml"),
            """
            schema: storyforge.data-model/v1
            id: result-item
            name: Result item
            version: 1.0.0
            kind: object
            description: One foreach result.
            fields:
              - name: id
                type: string
                required: true
                description: The item id.
              - name: index
                type: integer
                required: true
                description: The item index.
              - name: result
                type: string
                required: true
                description: The operation result.
            """);
        File.WriteAllText(
            Path.Combine(models, "results.yaml"),
            """
            schema: storyforge.data-model/v1
            id: results
            name: Results
            version: 1.0.0
            kind: object
            description: Foreach results.
            fields:
              - name: items
                type: array
                required: true
                description: One result per item.
                items:
                  model: models/result-item.yaml
            """);
        File.WriteAllText(
            Path.Combine(root, "workflow.yaml"),
            $"""
            schema: storyforge.workflow/v2
            id: foreach-apply-test
            name: Foreach apply test
            version: 1.0.0
            description: A package for the foreach apply tests.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - deterministic-transform@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The item.
            models:
              - path: models/brief.yaml
              - path: models/result-item.yaml
              - path: models/results.yaml
            steps:
              - id: apply
                uses: foreach.apply@1.0.0
                description: Format the item.
                config:
                  operation: {operation}
                  {configLine}
                inputs:
                  - name: items
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: result
                    model: models/results.yaml
            """);
    }

    private static string Describe(IReadOnlyList<WorkflowDiagnostic> diagnostics) =>
        string.Join(
            Environment.NewLine,
            diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-resilience-{Guid.NewGuid():N}");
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
                Content = new StringContent(
                    _responseJson,
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }
}
