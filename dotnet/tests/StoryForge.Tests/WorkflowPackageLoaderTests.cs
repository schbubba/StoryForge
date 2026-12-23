using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// The platform can discover portable packages, resolve relative references
/// and reject contracts it cannot execute.
/// </summary>
public sealed class WorkflowPackageLoaderTests
{
    private static readonly WorkflowPackageLoader Loader =
        new(WorkflowStepTypeCatalog.Platform);

    [Fact]
    public void Example_package_loads_with_all_models_and_steps()
    {
        var result = Loader.Load(Path.Combine(RepositoryRoot(), "workflows", "example-story"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var package = result.Package!;
        Assert.Equal("example-story", package.Id);
        Assert.Equal("1.0.0", package.Version);
        Assert.Equal("example", package.Category);
        Assert.Equal("story", package.Subcategory);
        Assert.Equal(4, package.Models.Count);
        Assert.Equal(2, package.Steps.Count);
        Assert.Equal("models/brief.yaml", package.Steps[0].Inputs[0].ModelPath);
        Assert.Equal("models/draft.yaml", package.Steps[1].Inputs[0].ModelPath);
        Assert.Equal("draft.text", package.Steps[1].Inputs[0].From);
        Assert.Equal("draft", package.Steps[1].DependsOn[0]);
        Assert.Equal(
            "models/character.yaml",
            package.Models.Single(model => model.Id == "brief")
                .Fields.Single(field => field.Name == "narrator")
                .Reference);
    }

    [Fact]
    public void Statement_of_work_pilot_package_loads_with_typed_intake_and_draft_output()
    {
        var result = Loader.Load(
            Path.Combine(RepositoryRoot(), "workflows", "statement-of-work"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var package = result.Package!;
        Assert.Equal("statement-of-work", package.Id);
        Assert.Equal("1.0.0", package.Version);
        Assert.Equal("professional-services", package.Metadata["domain"]);
        Assert.Single(package.Inputs);
        Assert.Equal("intake", package.Inputs[0].Name);
        Assert.Equal("models/intake.yaml", package.Inputs[0].ModelPath);
        Assert.True(package.Inputs[0].Required);
        Assert.Single(package.Outputs);
        Assert.Equal("draft", package.Outputs[0].Name);
        Assert.Equal("draft.text", package.Outputs[0].From);
        Assert.Equal(2, package.Models.Count);
        var draft = Assert.Single(package.Steps);
        Assert.Equal("draft", draft.Id);
        Assert.Equal("text.generate", draft.TypeId);
        Assert.Equal("inputs.intake", draft.Inputs.Single().From);
        Assert.Contains("{{request}}", draft.Configuration["template"], StringComparison.Ordinal);
        Assert.Equal("business", package.Category);
        Assert.Equal("professional-services", package.Subcategory);
        Assert.Equal(
            ["text-generation@1.0.0"],
            package.RequiredCapabilities);
        Assert.False(string.IsNullOrWhiteSpace(draft.Configuration["instruction"]));
        Assert.False(string.IsNullOrWhiteSpace(draft.Configuration["system"]));
        Assert.DoesNotContain(
            "short-drama",
            package.Description,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Statement_of_work_example_intake_matches_its_model_and_package_has_no_provider_values()
    {
        var root = Path.Combine(RepositoryRoot(), "workflows", "statement-of-work");
        var result = Loader.Load(root);

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var package = result.Package!;
        var models = package.Models.ToDictionary(
            model => model.SourcePath,
            StringComparer.Ordinal);
        var intake = package.Models.Single(model => model.Id == "intake");
        var examplePath = Path.Combine(root, "examples", "intake.json");
        var example = JsonNode.Parse(File.ReadAllText(examplePath))!;
        var intakeValue = example["intake"]!;
        Assert.Empty(WorkflowValueValidator.Validate(intake, intakeValue, models));

        var missingRequired = JsonNode.Parse(intakeValue.ToJsonString())!.AsObject();
        missingRequired.Remove("engagementTitle");
        Assert.Contains(
            WorkflowValueValidator.Validate(intake, missingRequired, models),
            error => error.Contains("engagementTitle", StringComparison.Ordinal));

        var packageText = string.Join(
            '\n',
            Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(File.ReadAllText));
        foreach (var forbidden in new[]
                 {
                     "openai", "anthropic", "azure", "lmstudio", "ollama",
                     "http://", "https://", "organizationId", "org_",
                 })
        {
            Assert.DoesNotContain(
                forbidden,
                packageText,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Default_discovery_excludes_archived_story_packages()
    {
        var result = Loader.Discover(Path.Combine(RepositoryRoot(), "workflows"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Equal(5, result.Packages.Count);
        Assert.DoesNotContain(
            result.Packages,
            package => package.Id.StartsWith("short-drama", StringComparison.Ordinal));
        Assert.Contains(result.Packages, package => package.Id == "example-story");
    }

    [Fact]
    public void Archived_story_packages_validate_from_archive_directory()
    {
        var result = Loader.Discover(
            Path.Combine(RepositoryRoot(), "archive", "workflows"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Equal(2, result.Packages.Count);
        Assert.Contains(
            result.Packages,
            package => package.Id == "short-drama-episode" && package.Version == "1.0.0");
        Assert.Contains(
            result.Packages,
            package => package.Id == "short-drama-production" && package.Version == "1.0.0");
    }

    [Fact]
    public void Short_drama_package_loads_with_general_step_types()
    {
        var result = Loader.Load(
            Path.Combine(RepositoryRoot(), "archive", "workflows", "short-drama-episode"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var package = result.Package!;
        Assert.Equal("short-drama-episode", package.Id);
        Assert.Equal("short-drama", package.Metadata["domain"]);
        Assert.Equal(12, package.Models.Count);
        Assert.Equal(3, package.Steps.Count);
        Assert.Equal("plan.generate", package.Steps[0].TypeId);
        Assert.Equal("planning", package.Steps[0].Metadata["role"]);
        Assert.Equal("models/episode-outline.yaml", package.Steps[1].Inputs.Single(
            input => input.Name == "plan").ModelPath);
        Assert.Equal("outline.plan", package.Steps[1].Inputs.Single(
            input => input.Name == "plan").From);
        Assert.Equal(
            "models/story-context.yaml",
            package.Steps[1].Inputs.Single(input => input.Name == "structuredContext")
                .ModelPath);
        Assert.Equal(
            "models/episode-brief.yaml",
            package.Steps[2].Inputs.Single(input => input.Name == "brief").ModelPath);
        Assert.Equal(
            "models/story-context.yaml",
            package.Steps[2].Inputs.Single(input => input.Name == "context").ModelPath);
        Assert.Equal(
            "models/qa-review.yaml",
            package.Steps[2].Outputs.Single(output => output.Name == "result").ModelPath);
        Assert.Contains(
            "{{plan}}",
            package.Steps[1].Configuration["template"],
            StringComparison.Ordinal);
        Assert.Equal("text", package.Steps[1].Configuration["format"]);
        Assert.Equal("json", package.Steps[0].Configuration["format"]);
        var cast = package.Models.Single(model => model.Id == "episode-brief")
            .Fields.Single(field => field.Name == "cast");
        Assert.Equal(WorkflowFieldType.Reference, cast.Items!.Type);
        Assert.Equal("models/cast-member.yaml", cast.Items.Reference);
        var acts = package.Models.Single(model => model.Id == "episode-outline")
            .Fields.Single(field => field.Name == "acts");
        Assert.Equal("models/episode-act.yaml", acts.Items!.Reference);
        var scenes = package.Models.Single(model => model.Id == "episode-act")
            .Fields.Single(field => field.Name == "scenes");
        Assert.Equal("models/episode-scene.yaml", scenes.Items!.Reference);
        var beats = package.Models.Single(model => model.Id == "episode-scene")
            .Fields.Single(field => field.Name == "beats");
        Assert.Equal(WorkflowFieldType.String, beats.Items!.Type);
    }

    [Fact]
    public void Production_shot_plan_model_accepts_a_complete_shot()
    {
        var result = Loader.Load(
            Path.Combine(RepositoryRoot(), "archive", "workflows", "short-drama-production"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var package = result.Package!;
        var models = package.Models.ToDictionary(
            model => model.SourcePath,
            StringComparer.Ordinal);
        var shotPlan = package.Models.Single(model => model.Id == "shot-plan");
        Assert.Equal(
            "6",
            shotPlan.Fields.Single(field => field.Name == "shots")
                .Constraints["max-items"]);
        var value = JsonNode.Parse(
            """
            {
              "shots": [
                {
                  "id": "shot-01",
                  "sceneId": "scene-01",
                  "index": 0,
                  "seconds": 6,
                  "location": "street",
                  "timeOfDay": "night",
                  "action": "A car stops.",
                  "camera": "wide",
                  "prompt": "A car stops on a wet street at night.",
                  "aspect": "16:9"
                }
              ]
            }
            """)!;

        var errors = WorkflowValueValidator.Validate(shotPlan, value, models);

        Assert.Empty(errors);

        var sevenShots = JsonNode.Parse(value.ToJsonString())!.AsObject();
        var shotItems = sevenShots["shots"]!.AsArray();
        var firstShot = shotItems[0]
            ?? throw new InvalidOperationException("The shot list is empty.");
        while (shotItems.Count < 7)
        {
            shotItems.Add(firstShot.DeepClone());
        }

        var capErrors = WorkflowValueValidator.Validate(shotPlan, sevenShots, models);

        Assert.Contains(
            capErrors,
            error => error.Contains("at most 6 items", StringComparison.Ordinal));
    }

    [Fact]
    public void Copied_short_drama_package_resolves_relative_paths()
    {
        using var package = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));

        var result = Loader.Load(package.Path);

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Equal(
            "models/episode-outline.yaml",
            result.Package!.Models.Single(model => model.Id == "episode-outline").SourcePath);
        Assert.Equal("outline.plan", result.Package.Steps[1].Inputs.Single(
            input => input.Name == "plan").From);
    }

    [Fact]
    public void Workflow_idea_research_package_loads_with_generic_steps()
    {
        var result = Loader.Load(
            Path.Combine(RepositoryRoot(), "workflows", "workflow-idea-research"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var package = result.Package!;
        Assert.Equal("workflow-idea-research", package.Id);
        Assert.Equal("1.0.0", package.Version);
        Assert.Single(package.Inputs);
        Assert.Equal("brief", package.Inputs[0].Name);
        Assert.Equal(9, package.Models.Count);
        Assert.Equal(6, package.Steps.Count);
        Assert.Equal(2, package.Outputs.Count);
        var quality = package.Steps.Single(step => step.Id == "quality");
        Assert.Equal("evaluate", quality.TypeId);
        Assert.Equal("models/workflow-idea-set.yaml", quality.Configuration["model"]);
        Assert.Equal("ideate", quality.Configuration["retryStep"]);
        Assert.Contains(
            package.Outputs,
            output => output.Name == "report" && output.From == "report.text");
        var review = package.Steps.Single(step => step.Id == "review");
        Assert.Equal("text.review", review.TypeId);
        Assert.Equal("1.1.0", review.TypeVersion);
        Assert.Contains("plan", review.DependsOn);
        Assert.Equal(
            "plan.plan",
            review.Inputs.Single(input => input.Name == "criteria").From);
        Assert.Contains(
            "{{criteria}}",
            review.Configuration["template"],
            StringComparison.Ordinal);
        var dossier = package.Steps.Single(step => step.Id == "dossier");
        Assert.Equal("data.merge", dossier.TypeId);
        Assert.Equal(
            "ideate.plan",
            dossier.Inputs.Single(input => input.Name == "base").From);
        var report = package.Steps.Single(step => step.Id == "report");
        Assert.Equal(
            "dossier.result",
            report.Inputs.Single(input => input.Name == "structuredContext").From);
        Assert.Contains(
            "{{structuredContext}}",
            report.Configuration["template"],
            StringComparison.Ordinal);
    }

    [Fact]
    public void Freelancer_kit_approval_names_every_bundled_input()
    {
        var result = Loader.Load(
            Path.Combine(RepositoryRoot(), "workflows", "freelancer-onboarding-kit"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        var steps = result.Package!.Steps;
        var approval = steps.Single(step => step.Id == "approval");
        var bundle = steps.Single(step => step.Id == "bundle");
        var approved = approval.Inputs.Select(input => input.From)
            .ToHashSet(StringComparer.Ordinal);
        var bundled = bundle.Inputs.Select(input => input.From)
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(approved.SetEquals(bundled));
        Assert.Contains(
            approval.Inputs,
            input => input.Name == "cover" && input.From == "sanitize.svg");
        Assert.Contains(
            approval.Inputs,
            input => input.Name == "readme" && input.From == "readme.text");
        Assert.Contains("revise", steps.Single(step => step.Id == "cover").DependsOn);
        Assert.Contains("revise", steps.Single(step => step.Id == "collect").DependsOn);
        Assert.Contains("collect", steps.Single(step => step.Id == "readme").DependsOn);
    }

    [Fact]
    public void Freelancer_kit_declares_its_final_outputs()
    {
        var result = Loader.Load(
            Path.Combine(RepositoryRoot(), "workflows", "freelancer-onboarding-kit"));

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Equal(2, result.Package!.Outputs.Count);
        Assert.Contains(
            result.Package.Outputs,
            output => output.Name == "kit"
                && output.ModelPath == "models/bundle-asset.yaml"
                && output.From == "bundle.bundle");
        Assert.Contains(
            result.Package.Outputs,
            output => output.Name == "manifest"
                && output.ModelPath == "models/bundle-manifest.yaml"
                && output.From == "bundle.manifest");
    }

    [Fact]
    public void A_workflow_output_must_read_a_step_output_with_the_same_model()
    {
        using var package = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        package.Replace(
            "models:\n",
            "outputs:\n"
            + "  - name: draft\n"
            + "    model: models/episode-draft.yaml\n"
            + "    from: outline.plan\n"
            + "models:\n");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionModel
                && diagnostic.Message.Contains("outline.plan", StringComparison.Ordinal));
    }

    [Fact]
    public void A_workflow_output_must_name_an_existing_step_output()
    {
        using var package = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        package.Replace(
            "models:\n",
            "outputs:\n"
            + "  - name: draft\n"
            + "    model: models/episode-draft.yaml\n"
            + "    from: draft.missing\n"
            + "models:\n");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionMissing
                && diagnostic.Message.Contains("draft.missing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_v1_package_cannot_declare_workflow_outputs()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "models:\n",
            "outputs:\n"
            + "  - name: draft\n"
            + "    model: models/draft.yaml\n"
            + "    from: draft.text\n"
            + "models:\n");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Message.Contains(
                "storyforge.workflow/v2",
                StringComparison.Ordinal));
    }

    [Fact]
    public void Freelancer_kit_refuses_a_bundle_input_the_approval_does_not_name()
    {
        using var package = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("workflows", "freelancer-onboarding-kit"));
        package.ReplaceIn(
            "workflow.yaml",
            "      - name: documents\n"
            + "        model: models/collected-documents.yaml\n"
            + "        from: collect.result\n"
            + "      - name: cover",
            "      - name: documents\n"
            + "        model: models/document-set.yaml\n"
            + "        from: draft.plan\n"
            + "      - name: cover");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Message.Contains("draft.plan", StringComparison.Ordinal)
                && diagnostic.Message.Contains("approval", StringComparison.Ordinal));
    }

    [Fact]
    public void Freelancer_kit_refuses_a_change_request_that_does_not_rerun_an_approval_input()
    {
        using var package = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("workflows", "freelancer-onboarding-kit"));
        package.ReplaceIn(
            "workflow.yaml",
            "    depends-on:\n      - design\n      - revise",
            "    depends-on:\n      - design");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Message.Contains("reviseStep", StringComparison.Ordinal)
                && diagnostic.Message.Contains("sanitize", StringComparison.Ordinal));
    }

    [Fact]
    public void Freelancer_kit_accepts_an_approval_input_the_bundle_does_not_package()
    {
        using var package = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("workflows", "freelancer-onboarding-kit"));
        package.ReplaceIn(
            "workflow.yaml",
            "      - name: cover\n"
            + "        model: models/svg-asset.yaml\n"
            + "        from: sanitize.svg\n"
            + "      - name: readme\n"
            + "        model: models/readme-document.yaml\n"
            + "        from: readme.text\n"
            + "    outputs:\n"
            + "      - name: bundle",
            "    outputs:\n      - name: bundle");
        package.ReplaceIn(
            "workflow.yaml",
            "    depends-on:\n      - design\n      - revise",
            "    depends-on:\n      - design");

        var result = Loader.Load(package.Path);

        Assert.True(result.IsValid, Describe(result.Diagnostics));
    }

    [Fact]
    public void Copied_package_resolves_relative_paths()
    {
        using var package = new PackageDirectory();
        var result = Loader.Load(package.Path);

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Equal(Path.GetFullPath(package.Path), result.Package!.RootDirectory);
        Assert.Equal(
            "models/draft.yaml",
            result.Package.Models.Single(model => model.Id == "draft").SourcePath);
    }

    [Fact]
    public void Discovery_loads_packages_and_reports_invalid_ones()
    {
        var root = TemporaryDirectory();
        try
        {
            var valid = new PackageDirectory(Path.Combine(root, "valid"));
            var invalid = new PackageDirectory(Path.Combine(root, "invalid"));
            invalid.Replace(
                "schema: storyforge.workflow/v1",
                "schema: storyforge.workflow/v9");

            var result = Loader.Discover(root);

            Assert.Single(result.Packages);
            Assert.Equal("example-story", result.Packages[0].Id);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.InvalidPackage);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Discovery_accepts_the_configured_directory_itself()
    {
        using var package = new PackageDirectory();
        var result = Loader.Discover(package.Path);

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Single(result.Packages);
    }

    [Fact]
    public void Loader_rejects_executable_files_and_null_entries()
    {
        using var executable = new PackageDirectory();
        File.WriteAllText(
            Path.Combine(executable.Path, "run.py"),
            "print('not allowed')\n");
        var executableResult = Loader.Load(executable.Path);
        Assert.Contains(
            executableResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FileNotAllowed);

        using var nullStep = new PackageDirectory();
        File.AppendAllText(nullStep.ManifestPath, "  - null\n");
        var nullStepResult = Loader.Load(nullStep.Path);
        Assert.Contains(
            nullStepResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepInvalid);

        using var nullModel = new PackageDirectory();
        nullModel.Replace(
            "  - path: models/brief.yaml",
            "  - null\n  - path: models/brief.yaml");
        var nullModelResult = Loader.Load(nullModel.Path);
        Assert.Contains(
            nullModelResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ModelInvalid);
    }

    [Fact]
    public void Loader_rejects_a_model_symlink_outside_the_package()
    {
        using var package = new PackageDirectory();
        var outsideRoot = TemporaryDirectory();
        try
        {
            var outside = Path.Combine(outsideRoot, "outside.yaml");
            File.Copy(Path.Combine(package.Path, "models", "character.yaml"), outside);
            var link = Path.Combine(package.Path, "models", "outside.yaml");
            try
            {
                File.CreateSymbolicLink(link, outside);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException
                    or PlatformNotSupportedException)
            {
                return;
            }

            package.Replace(
                "  - path: models/brief.yaml",
                "  - path: models/outside.yaml\n  - path: models/brief.yaml");
            var result = Loader.Load(package.Path);

            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ModelInvalid);
        }
        finally
        {
            Delete(outsideRoot);
        }
    }

    [Fact]
    public void Loader_reports_a_missing_manifest()
    {
        var root = TemporaryDirectory();
        try
        {
            var result = Loader.Load(root);

            Assert.False(result.IsValid);
            Assert.Null(result.Package);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ManifestMissing);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_reports_duplicate_and_unknown_yaml_keys()
    {
        using var duplicate = new PackageDirectory();
        File.AppendAllText(duplicate.ManifestPath, "id: example-story\n");

        var duplicateResult = Loader.Load(duplicate.Path);

        Assert.False(duplicateResult.IsValid);
        Assert.Contains(
            duplicateResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.InvalidYaml);

        using var unknown = new PackageDirectory();
        File.AppendAllText(unknown.ManifestPath, "unexpected: value\n");

        using var condition = new PackageDirectory();
        condition.Replace(
            "    depends-on:\n      - draft",
            "    depends-on:\n      - draft\n    unless: draft.succeeded");

        var unknownResult = Loader.Load(unknown.Path);

        Assert.False(unknownResult.IsValid);
        Assert.Contains(
            unknownResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.InvalidYaml);

        var conditionResult = Loader.Load(condition.Path);
        Assert.Contains(
            conditionResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.InvalidYaml);
    }

    [Fact]
    public void Loader_reports_missing_and_escaping_model_paths()
    {
        using var missing = new PackageDirectory();
        File.Delete(Path.Combine(missing.Path, "models", "brief.yaml"));
        var missingResult = Loader.Load(missing.Path);
        Assert.Contains(
            missingResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ModelMissing);

        using var escaping = new PackageDirectory();
        escaping.Replace("models/brief.yaml", "../brief.yaml");
        var escapingResult = Loader.Load(escaping.Path);
        Assert.Contains(
            escapingResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ModelInvalid);
    }

    [Fact]
    public void Loader_reports_unsupported_step_type_and_version()
    {
        using var type = new PackageDirectory();
        type.Replace("text.generate@1.0.0", "unknown.generate@1.0.0");
        var typeResult = Loader.Load(type.Path);
        Assert.Contains(
            typeResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepTypeUnsupported);

        using var version = new PackageDirectory();
        version.Replace("text.review@1.0.0", "text.review@9.9.9");
        var versionResult = Loader.Load(version.Path);
        Assert.Contains(
            versionResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepTypeUnsupported);
    }

    [Fact]
    public void Loader_reports_incompatible_port_model_kinds()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "      - name: request\n        model: models/brief.yaml",
            "      - name: request\n        model: models/draft.yaml");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepPortType);
    }

    [Fact]
    public void Loader_accepts_a_connected_input_without_a_declared_model()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "        model: models/draft.yaml\n        from: draft.text",
            "        from: draft.text");

        var result = Loader.Load(package.Path);

        Assert.True(result.IsValid, Describe(result.Diagnostics));
        Assert.Null(result.Package!.Steps[1].Inputs[0].ModelPath);
        Assert.Equal("draft.text", result.Package.Steps[1].Inputs[0].From);
    }

    [Fact]
    public void Loader_rejects_a_connected_input_with_a_mismatched_model()
    {
        using var package = new PackageDirectory();
        File.WriteAllText(
            Path.Combine(package.Path, "models", "alternate-draft.yaml"),
            "schema: storyforge.data-model/v1\n"
            + "id: alternate-draft\n"
            + "name: Alternate draft\n"
            + "version: 1.0.0\n"
            + "kind: text\n"
            + "description: Another text model.\n"
            + "fields: []\n");
        package.Replace(
            "  - path: models/draft.yaml",
            "  - path: models/alternate-draft.yaml\n  - path: models/draft.yaml");
        package.Replace(
            "        model: models/draft.yaml\n        from: draft.text",
            "        model: models/alternate-draft.yaml\n        from: draft.text");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        var diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Code == WorkflowDiagnosticCodes.StepConnectionModel);
        Assert.Contains("models/alternate-draft.yaml", diagnostic.Message);
        Assert.Contains("models/draft.yaml", diagnostic.Message);
        Assert.DoesNotContain(
            result.Diagnostics,
            item => item.Code == WorkflowDiagnosticCodes.StepPortType);
    }

    [Fact]
    public void Loader_reports_missing_and_unknown_configuration()
    {
        using var missing = new PackageDirectory();
        missing.Replace(
            "      instruction: Write a short scene from the request.",
            "      instruction: \"\"");
        var missingResult = Loader.Load(missing.Path);
        Assert.Contains(
            missingResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConfigMissing);

        using var unknown = new PackageDirectory();
        unknown.Replace(
            "      format: text",
            "      format: text\n      extra: value");
        var unknownResult = Loader.Load(unknown.Path);
        Assert.Contains(
            unknownResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConfigUnknown);
    }

    [Fact]
    public void Loader_rejects_an_output_budget_outside_the_step_contract()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "      format: text",
            "      format: text\n      maxTokens: 100");

        var result = Loader.Load(package.Path);

        Assert.False(result.IsValid);
        var diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Code == WorkflowDiagnosticCodes.StepConfigType);
        Assert.Contains("between 256 and 65536", diagnostic.Message);
    }

    [Fact]
    public void Session_fills_and_keeps_the_declared_output_budget()
    {
        var loaded = Loader.Load(
            Path.Combine(RepositoryRoot(), "workflows", "example-story"));
        Assert.True(loaded.IsValid, Describe(loaded.Diagnostics));
        var inputs = new Dictionary<string, JsonNode?>
        {
            ["request"] = new JsonObject { ["title"] = "T", ["premise"] = "P" },
        };
        var session = new WorkflowRunSession(loaded.Package!, inputs);
        var step = session.Steps[0];

        var withoutValue = session.CreateRequest(step, "run_test", null, null);
        Assert.Equal("8192", withoutValue.Configuration["maxTokens"]);

        using var package = new PackageDirectory();
        package.Replace(
            "      format: text",
            "      format: text\n      maxTokens: 4096");
        var custom = Loader.Load(package.Path);
        Assert.True(custom.IsValid, Describe(custom.Diagnostics));
        var customSession = new WorkflowRunSession(custom.Package!, inputs);
        var customRequest = customSession.CreateRequest(customSession.Steps[0], "run_test", null, null);
        Assert.Equal("4096", customRequest.Configuration["maxTokens"]);
    }

    [Fact]
    public void Loader_reports_unknown_and_missing_required_ports()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "      - name: request\n        model: models/brief.yaml",
            "      - name: input\n        model: models/brief.yaml");

        var result = Loader.Load(package.Path);

        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepPortUnknown);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepPortMissing);
    }

    [Fact]
    public void Loader_reports_dependency_and_connection_errors()
    {
        using var missing = new PackageDirectory();
        missing.Replace(
            "    depends-on:\n      - draft",
            "    depends-on:\n      - missing");
        var missingResult = Loader.Load(missing.Path);
        Assert.Contains(
            missingResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepDependencyMissing);
        Assert.Contains(
            missingResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionDependency);

        using var connection = new PackageDirectory();
        connection.Replace("from: draft.text", "from: draft.missing");
        var connectionResult = Loader.Load(connection.Path);
        Assert.Contains(
            connectionResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionMissing);

        using var wrongKind = new PackageDirectory();
        wrongKind.Replace(
            "        model: models/draft.yaml\n        from: draft.text",
            "        from: review.result");
        var wrongKindResult = Loader.Load(wrongKind.Path);
        Assert.Contains(
            wrongKindResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepPortType);

        using var cycle = new PackageDirectory();
        cycle.Replace(
            "    depends-on:\n      - draft",
            "    depends-on:\n      - review");
        var cycleResult = Loader.Load(cycle.Path);
        Assert.Contains(
            cycleResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepDependencyCycle);
    }

    [Fact]
    public void Loader_reports_invalid_array_items()
    {
        using var nonArray = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        nonArray.ReplaceIn(
            "models/episode-brief.yaml",
            "    constraints:\n      min-length: 1\n      max-length: 200",
            "    constraints:\n      min-length: 1\n      max-length: 200\n    items:\n      type: string");
        var nonArrayResult = Loader.Load(nonArray.Path);
        Assert.Contains(
            nonArrayResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FieldInvalid);

        using var missing = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        missing.ReplaceIn(
            "models/episode-brief.yaml",
            "models/cast-member.yaml",
            "models/missing.yaml");
        var missingResult = Loader.Load(missing.Path);
        Assert.Contains(
            missingResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FieldReference);

        using var self = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        self.ReplaceIn(
            "models/episode-act.yaml",
            "models/episode-scene.yaml",
            "models/episode-act.yaml");
        var selfResult = Loader.Load(self.Path);
        Assert.Contains(
            selfResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FieldReference);

        using var unsupported = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        unsupported.ReplaceIn(
            "models/episode-scene.yaml",
            "    items:\n      type: string",
            "    items:\n      type: object");
        var unsupportedResult = Loader.Load(unsupported.Path);
        Assert.Contains(
            unsupportedResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FieldInvalid);

        using var text = new PackageDirectory(
            TemporaryDirectory(),
            Path.Combine("archive", "workflows", "short-drama-episode"));
        text.ReplaceIn(
            "models/episode-brief.yaml",
            "models/cast-member.yaml",
            "models/episode-draft.yaml");
        var textResult = Loader.Load(text.Path);
        Assert.Contains(
            textResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FieldInvalid);

    }

    [Fact]
    public void Loader_reports_model_constraint_and_reference_errors()
    {
        using var fractional = new PackageDirectory();
        fractional.ReplaceIn("models/review.yaml", "      minimum: 1", "      minimum: 1.5");
        var fractionalResult = Loader.Load(fractional.Path);
        Assert.Contains(
            fractionalResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ConstraintInvalid);

        using var package = new PackageDirectory();
        package.ReplaceIn("models/review.yaml", "      minimum: 1", "      minimum: 9");
        package.Append(
            Path.Combine("models", "review.yaml"),
            "  - name: character\n"
            + "    type: reference\n"
            + "    required: false\n"
            + "    model: models/missing.yaml\n");

        var result = Loader.Load(package.Path);

        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ConstraintInvalid);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.FieldReference);
    }

    [Fact]
    public void Loader_reports_missing_required_capability()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "requirements:\n  capabilities:\n    - text-generation@1.0.0",
            "requirements: {}");

        var result = Loader.Load(package.Path);

        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.CapabilityMissing);
    }

    [Fact]
    public void Loader_reports_unsupported_capability_and_version()
    {
        using var version = new PackageDirectory();
        version.Replace(
            "    - text-generation@1.0.0",
            "    - text-generation@9.9.9");
        var versionResult = Loader.Load(version.Path);
        Assert.Contains(
            versionResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.CapabilityUnsupported);
        Assert.DoesNotContain(
            versionResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.CapabilityMissing);

        using var unknown = new PackageDirectory();
        unknown.Replace(
            "    - text-generation@1.0.0",
            "    - unknown-capability@1.0.0");
        var unknownResult = Loader.Load(unknown.Path);
        Assert.Contains(
            unknownResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.CapabilityUnsupported);

        using var versionless = new PackageDirectory();
        versionless.Replace("    - text-generation@1.0.0", "    - text-generation");
        var versionlessResult = Loader.Load(versionless.Path);
        Assert.True(versionlessResult.IsValid, Describe(versionlessResult.Diagnostics));
    }

    [Fact]
    public void Loader_validates_category_and_subcategory_metadata()
    {
        using var legacy = new PackageDirectory();
        legacy.Replace("category: example\nsubcategory: story\n", string.Empty);
        var legacyResult = Loader.Load(legacy.Path);
        Assert.True(legacyResult.IsValid, Describe(legacyResult.Diagnostics));
        Assert.Null(legacyResult.Package!.Category);
        Assert.Null(legacyResult.Package.Subcategory);

        using var badCategory = new PackageDirectory();
        badCategory.Replace("category: example", "category: Example Category");
        var badCategoryResult = Loader.Load(badCategory.Path);
        Assert.Contains(
            badCategoryResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid
                && diagnostic.Message.Contains("category", StringComparison.Ordinal));

        using var badSubcategory = new PackageDirectory();
        badSubcategory.Replace("subcategory: story", "subcategory: story_extra");
        var badSubcategoryResult = Loader.Load(badSubcategory.Path);
        Assert.Contains(
            badSubcategoryResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid
                && diagnostic.Message.Contains("subcategory", StringComparison.Ordinal));

        using var hyphenCategory = new PackageDirectory();
        hyphenCategory.Replace("category: example", "category: example-");
        var hyphenCategoryResult = Loader.Load(hyphenCategory.Path);
        Assert.Contains(
            hyphenCategoryResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid
                && diagnostic.Message.Contains("category", StringComparison.Ordinal));

        using var longSubcategory = new PackageDirectory();
        longSubcategory.Replace("subcategory: story", $"subcategory: {new string('a', 65)}");
        var longSubcategoryResult = Loader.Load(longSubcategory.Path);
        Assert.Contains(
            longSubcategoryResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid
                && diagnostic.Message.Contains("subcategory", StringComparison.Ordinal));

        using var orphan = new PackageDirectory();
        orphan.Replace("category: example\n", string.Empty);
        var orphanResult = Loader.Load(orphan.Path);
        Assert.Contains(
            orphanResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid
                && diagnostic.Message.Contains("requires a category", StringComparison.Ordinal));
    }

    [Fact]
    public void Loader_reports_invalid_metadata()
    {
        using var key = new PackageDirectory();
        key.Replace("  domain: example", "  bad key: example");
        var keyResult = Loader.Load(key.Path);
        Assert.Contains(
            keyResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid);

        using var value = new PackageDirectory();
        value.Replace(
            "  purpose: Minimal reference package for the workflow format.",
            "  purpose: " + new string('x', 201));
        var valueResult = Loader.Load(value.Path);
        Assert.Contains(
            valueResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid);

        using var emptyStep = new PackageDirectory();
        emptyStep.Replace(
            "    description: Turn the brief into a short draft.",
            "    description: Turn the brief into a short draft.\n    metadata:\n      role:");
        var emptyStepResult = Loader.Load(emptyStep.Path);
        Assert.Contains(
            emptyStepResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid);

        using var many = new PackageDirectory();
        var entries = string.Join(
            "\n",
            Enumerable.Range(0, 33).Select(index => $"  key{index}: value"));
        many.Replace(
            "metadata:\n  domain: example\n  purpose: Minimal reference package for the workflow format.",
            "metadata:\n" + entries);
        var manyResult = Loader.Load(many.Path);
        Assert.Contains(
            manyResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.MetadataInvalid);
    }

    [Fact]
    public void Platform_step_capabilities_exist_in_the_capability_catalog()
    {
        foreach (var type in WorkflowStepTypeCatalog.Platform.Definitions)
        {
            foreach (var capability in type.Execution.Capabilities)
            {
                Assert.True(
                    WorkflowCapabilityCatalog.Platform.Supports(capability, null),
                    $"Step type '{type.Id}' requires unknown capability '{capability}'.");
            }
        }
    }

    [Fact]
    public void Loader_reports_duplicate_models_and_steps()
    {
        using var model = new PackageDirectory();
        model.Replace(
            "  - path: models/draft.yaml",
            "  - path: models/draft.yaml\n  - path: models/draft.yaml");
        var modelResult = Loader.Load(model.Path);
        Assert.Contains(
            modelResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.ModelDuplicate);

        using var step = new PackageDirectory();
        File.AppendAllText(
            step.ManifestPath,
            "  - id: draft\n"
            + "    uses: text.generate@1.0.0\n"
            + "    description: Duplicate draft.\n"
            + "    config:\n"
            + "      instruction: Duplicate.\n"
            + "    inputs:\n"
            + "      - name: request\n"
            + "        model: models/brief.yaml\n"
            + "    outputs:\n"
            + "      - name: text\n"
            + "        model: models/draft.yaml\n");
        var stepResult = Loader.Load(step.Path);
        Assert.Contains(
            stepResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepDuplicate);
    }

    [Fact]
    public void Loader_reports_incompatible_runtime_contract()
    {
        using var package = new PackageDirectory();
        package.Replace(
            "storyforge.workflow-runtime/v1",
            "storyforge.workflow-runtime/v2");

        var result = Loader.Load(package.Path);

        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.InvalidPackage);
    }

    [Fact]
    public void Conditional_steps_require_a_valid_condition_and_dependency()
    {
        const string description =
            "    description: Review the draft against a clarity and pacing rubric.\n";

        using var valid = new PackageDirectory();
        valid.Replace(
            description,
            description + "    when: \"draft.text contains The\"\n");
        var validResult = Loader.Load(valid.Path);
        Assert.True(validResult.IsValid, Describe(validResult.Diagnostics));
        Assert.Equal("draft.text contains The", validResult.Package!.Steps[1].When);

        using var nested = new PackageDirectory();
        nested.ReplaceIn(
            "models/review.yaml",
            "  - name: notes",
            "  - name: tags\n    type: array\n    items:\n      type: string\n  - name: notes");
        nested.Append(
            "workflow.yaml",
            """
              - id: follow-up
                uses: text.generate@1.0.0
                description: Write a follow-up when the review score is low.
                depends-on:
                  - review
                when: "review.result.score < 4"
                config:
                  instruction: Write a follow-up.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/review.yaml
                    from: review.result
                outputs:
                  - name: text
                    model: models/draft.yaml
              - id: follow-up-2
                uses: text.generate@1.0.0
                description: Write a second follow-up.
                depends-on:
                  - follow-up
                  - review
                when: "review.result.tags.0 == 'a'"
                config:
                  instruction: Write a second follow-up.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/review.yaml
                    from: review.result
                outputs:
                  - name: text
                    model: models/draft.yaml
            """);
        var nestedResult = Loader.Load(nested.Path);
        Assert.True(nestedResult.IsValid, Describe(nestedResult.Diagnostics));
        Assert.Equal("review.result.score < 4", nestedResult.Package!.Steps[2].When);
        Assert.Equal("review.result.tags.0 == 'a'", nestedResult.Package.Steps[3].When);

        using var grammar = new PackageDirectory();
        grammar.Replace(
            description,
            description + "    when: \"draft.text ~~ The\"\n");
        var grammarResult = Loader.Load(grammar.Path);
        Assert.Contains(
            grammarResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepInvalid
                && diagnostic.Message.Contains("must look like", StringComparison.Ordinal));

        using var output = new PackageDirectory();
        output.Replace(
            description,
            description + "    when: \"draft.missing == 1\"\n");
        var outputResult = Loader.Load(output.Path);
        Assert.Contains(
            outputResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionMissing
                && diagnostic.Message.Contains("missing output", StringComparison.Ordinal));

        using var source = new PackageDirectory();
        source.Replace(
            description,
            description + "    when: \"missing.text == 1\"\n");
        var sourceResult = Loader.Load(source.Path);
        Assert.Contains(
            sourceResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionMissing
                && diagnostic.Message.Contains("missing step", StringComparison.Ordinal));

        using var path = new PackageDirectory();
        path.Replace(
            description,
            description + "    when: \"draft.text.missing == 1\"\n");
        var pathResult = Loader.Load(path.Path);
        Assert.Contains(
            pathResult.Diagnostics,
            diagnostic => diagnostic.Message.Contains(
                "goes through non-object model",
                StringComparison.Ordinal));

        using var dependency = new PackageDirectory();
        dependency.Replace("    depends-on:\n      - draft\n", "    depends-on: []\n");
        dependency.Replace(
            description,
            description + "    when: \"draft.text contains The\"\n");
        var dependencyResult = Loader.Load(dependency.Path);
        Assert.Contains(
            dependencyResult.Diagnostics,
            diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConnectionDependency
                && diagnostic.Message.Contains("condition reads", StringComparison.Ordinal));
    }

    [Fact]
    public void Discovery_reports_duplicate_package_identities()
    {
        var root = TemporaryDirectory();
        try
        {
            _ = new PackageDirectory(Path.Combine(root, "first"));
            _ = new PackageDirectory(Path.Combine(root, "second"));

            var result = Loader.Discover(root);

            Assert.Single(result.Packages);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.DuplicatePackage);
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
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-workflow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Describe(IReadOnlyList<WorkflowDiagnostic> diagnostics)
    {
        return string.Join(
            Environment.NewLine,
            diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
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

    private sealed class PackageDirectory : IDisposable
    {
        public PackageDirectory()
            : this(TemporaryDirectory())
        {
        }

        public PackageDirectory(string path)
            : this(path, System.IO.Path.Combine("workflows", "example-story"))
        {
        }

        public PackageDirectory(string path, string source)
        {
            Path = System.IO.Path.GetFullPath(path);
            CopyDirectory(
                System.IO.Path.Combine(RepositoryRoot(), source),
                Path);
        }

        public string Path { get; }

        public string ManifestPath => System.IO.Path.Combine(
            Path,
            WorkflowPackageConstants.ManifestFileName);

        public void Replace(string oldValue, string newValue)
        {
            var text = Normalize(File.ReadAllText(ManifestPath));
            Assert.Contains(oldValue, text);
            File.WriteAllText(
                ManifestPath,
                text.Replace(oldValue, newValue, StringComparison.Ordinal));
        }

        public void ReplaceIn(string relativePath, string oldValue, string newValue)
        {
            var path = System.IO.Path.Combine(Path, relativePath);
            var text = Normalize(File.ReadAllText(path));
            Assert.Contains(oldValue, text);
            File.WriteAllText(
                path,
                text.Replace(oldValue, newValue, StringComparison.Ordinal));
        }

        private static string Normalize(string text) =>
            text.Replace("\r\n", "\n", StringComparison.Ordinal);

        public void Append(string relativePath, string text)
        {
            File.AppendAllText(System.IO.Path.Combine(Path, relativePath), text);
        }

        public void Dispose()
        {
            Delete(Path);
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, System.IO.Path.Combine(destination, System.IO.Path.GetFileName(file)));
            }

            foreach (var directory in Directory.GetDirectories(source))
            {
                CopyDirectory(
                    directory,
                    System.IO.Path.Combine(destination, System.IO.Path.GetFileName(directory)));
            }
        }
    }
}
