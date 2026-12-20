using System.Text.RegularExpressions;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace StoryForge.App.Web.Workflows;

/// <summary>
/// Writes a builder draft to the canonical package layout and reads packages
/// back into editable drafts. The loader remains the authority on validity.
/// </summary>
internal static partial class WorkflowBuilderPackage
{
    internal const string RuntimeContract = "storyforge.workflow-runtime/v1";
    internal const string DefaultSchema = "storyforge.workflow/v2";
    internal const string DataModelSchema = "storyforge.data-model/v1";
    internal const string ManifestFileName = "workflow.yaml";
    internal const int MaxArchiveEntries = 500;
    internal const int MaxArchiveFileBytes = 2 * 1024 * 1024;
    internal const int MaxArchiveTotalBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".yaml",
            ".yml",
            ".md",
            ".markdown",
            ".json",
            ".txt",
        };

    private static readonly Regex StepMention = new(
        "Step '([^']+)'",
        RegexOptions.CultureInvariant);

    private static readonly Regex SensitiveKey = new(
        "(api[-_]?key|secret|password|passwd|credential|access[-_]?token|auth[-_]?token)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(HyphenatedNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    /// <summary>Writes the draft as package files and returns builder-level issues.</summary>
    public static List<WorkflowBuilderDiagnosticDto> Materialize(
        WorkflowBuilderDraftRecord draft,
        string destination,
        string? overrideVersion = null,
        IDictionary<string, string>? modelIdByPath = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        Directory.CreateDirectory(destination);
        var issues = new List<WorkflowBuilderDiagnosticDto>();
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effectivePaths = new List<string>(draft.Models.Count);
        var rewrites = new Dictionary<string, string>(StringComparer.Ordinal);

        ScanSecrets(draft, issues);

        for (var index = 0; index < draft.Models.Count; index++)
        {
            var model = draft.Models[index];
            var original = model.Path?.Trim() ?? string.Empty;
            var normalizedOriginal = NormalizePackagePath(original);
            var effective = normalizedOriginal;
            if (effective is null
                || !HasAllowedExtension(effective)
                || !usedPaths.Add(effective))
            {
                if (effective is not null && HasAllowedExtension(effective))
                {
                    issues.Add(new(
                        "builder.model-path-duplicate",
                        "error",
                        $"Model '{model.Id}' path '{effective}' is already used. Each model needs its own YAML file.",
                        ModelId: WorkflowBuilderNormalization.NullIfBlank(model.Id),
                        File: effective));
                }
                else if (original.Length > 0)
                {
                    issues.Add(new(
                        "builder.model-path-invalid",
                        "error",
                        $"Model '{model.Id}' path '{original}' must be a package-relative .yaml or .yml path.",
                        ModelId: WorkflowBuilderNormalization.NullIfBlank(model.Id),
                        File: ManifestFileName));
                }

                effective = FallbackModelPath(model, index, usedPaths);
                usedPaths.Add(effective);
            }

            effectivePaths.Add(effective);
            if (modelIdByPath is not null && !string.IsNullOrWhiteSpace(model.Id))
            {
                modelIdByPath[effective] = model.Id.Trim();
            }

            if (normalizedOriginal is not null)
            {
                rewrites[normalizedOriginal] = effective;
            }

            var derived = DerivedModelPath(model);
            if (derived is not null && !rewrites.ContainsKey(derived))
            {
                rewrites[derived] = effective;
            }
        }

        for (var index = 0; index < draft.Models.Count; index++)
        {
            var model = draft.Models[index];
            var effective = effectivePaths[index];
            var modelYaml = new BuilderModelYaml
            {
                Schema = DataModelSchema,
                Id = model.Id?.Trim(),
                Name = model.Name?.Trim(),
                Version = model.Version?.Trim(),
                Kind = model.Kind?.Trim().ToLowerInvariant(),
                Description = model.Description?.Trim(),
                Fields = model.Fields.Select(field => new BuilderFieldYaml
                {
                    Name = field.Name?.Trim(),
                    Type = field.Type?.Trim().ToLowerInvariant(),
                    Required = field.Required,
                    Description = WorkflowBuilderNormalization.NullIfBlank(field.Description),
                    Model = WorkflowBuilderNormalization.NullIfBlank(field.Model),
                    Items = field.Items is null
                        ? null
                        : new BuilderItemsYaml
                        {
                            Type = WorkflowBuilderNormalization.NullIfBlank(field.Items.Type)?.ToLowerInvariant(),
                            Model = WorkflowBuilderNormalization.NullIfBlank(field.Items.Model),
                        },
                    Constraints = field.Constraints.Count == 0
                        ? null
                        : field.Constraints.ToDictionary(
                            pair => pair.Key,
                            pair => pair.Value ?? string.Empty,
                            StringComparer.Ordinal),
                }).ToList(),
            };
            WriteText(
                destination,
                effective,
                Serializer.Serialize(modelYaml));
        }

        var manifest = new BuilderWorkflowYaml
        {
            Schema = WorkflowBuilderNormalization.NullIfBlank(draft.Schema) ?? DefaultSchema,
            Id = draft.Id?.Trim(),
            Name = draft.Name?.Trim(),
            Version = overrideVersion ?? draft.Version?.Trim(),
            Description = draft.Description?.Trim(),
            Category = WorkflowBuilderNormalization.NullIfBlank(draft.Category)?.Trim(),
            Subcategory = WorkflowBuilderNormalization.NullIfBlank(draft.Subcategory)?.Trim(),
            Metadata = draft.Metadata.Count == 0
                ? null
                : draft.Metadata.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value ?? string.Empty,
                    StringComparer.Ordinal),
            Runtime = new BuilderRuntimeYaml { Contract = RuntimeContract },
            Requirements = new BuilderRequirementsYaml
            {
                Capabilities = draft.RequiredCapabilities
                    .Where(capability => !string.IsNullOrWhiteSpace(capability))
                    .Select(capability => capability.Trim())
                    .ToList(),
            },
            Inputs = draft.Inputs.Select(input => new BuilderInputYaml
            {
                Name = input.Name?.Trim(),
                Model = RewriteModel(input.Model, rewrites),
                Required = input.Required,
                Description = WorkflowBuilderNormalization.NullIfBlank(input.Description),
            }).ToList(),
            Outputs = draft.Outputs.Select(output => new BuilderOutputYaml
            {
                Name = output.Name?.Trim(),
                Model = RewriteModel(output.Model, rewrites),
                From = output.From?.Trim(),
            }).ToList(),
            Models = effectivePaths
                .Select(path => new BuilderModelReferenceYaml { Path = path })
                .ToList(),
            Steps = draft.Steps.Select(step => new BuilderStepYaml
            {
                Id = step.Id?.Trim(),
                Uses = WorkflowBuilderNormalization.NullIfBlank(step.Type) is { } type
                    ? $"{type.Trim()}@{step.Version?.Trim()}"
                    : string.Empty,
                Description = step.Description?.Trim(),
                When = WorkflowBuilderNormalization.NullIfBlank(step.When)?.Trim(),
                ServiceKind = WorkflowBuilderNormalization.NullIfBlank(step.ServiceKind)?.Trim(),
                Operation = WorkflowBuilderNormalization.NullIfBlank(step.Operation)?.Trim(),
                Metadata = step.Metadata.Count == 0
                    ? null
                    : step.Metadata.ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value ?? string.Empty,
                        StringComparer.Ordinal),
                Config = step.Configuration.Count == 0
                    ? null
                    : step.Configuration.ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value ?? string.Empty,
                        StringComparer.Ordinal),
                Inputs = step.Inputs.Select(input => new BuilderStepInputYaml
                {
                    Name = input.Name?.Trim(),
                    Model = RewriteModel(input.Model, rewrites),
                    From = WorkflowBuilderNormalization.NullIfBlank(input.From)?.Trim(),
                }).ToList(),
                Outputs = step.Outputs.Select(output => new BuilderStepOutputYaml
                {
                    Name = output.Name?.Trim(),
                    Model = RewriteModel(output.Model, rewrites) ?? string.Empty,
                }).ToList(),
                DependsOn = step.DependsOn
                    .Where(dependency => !string.IsNullOrWhiteSpace(dependency))
                    .Select(dependency => dependency.Trim())
                    .ToList(),
            }).ToList(),
        };
        WriteText(destination, ManifestFileName, Serializer.Serialize(manifest));

        WriteAdditionalFiles(draft, destination, effectivePaths, issues);

        if (draft.Outputs.Count == 0)
        {
            issues.Add(new(
                "builder.no-final-outputs",
                "warning",
                "This workflow declares no final outputs. Runs still execute, but the package names no deliverables.",
                File: ManifestFileName));
        }

        return issues;
    }

    /// <summary>Maps a loaded package and its extra files to a new draft record.</summary>
    public static WorkflowBuilderDraftRecord ToDraftRecord(
        WorkflowPackage package,
        string draftId,
        Dictionary<string, string> additionalFiles,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(package);

        return new WorkflowBuilderDraftRecord(
            draftId,
            package.Schema,
            package.Id,
            package.Name,
            package.Version,
            package.Description,
            WorkflowBuilderNormalization.NullIfBlank(package.Category),
            WorkflowBuilderNormalization.NullIfBlank(package.Subcategory),
            package.Metadata.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.Ordinal),
            package.RequiredCapabilities.ToList(),
            package.Inputs.Select(input => new WorkflowInputDto(
                input.Name,
                input.ModelPath,
                input.Required,
                input.Description)).ToList(),
            package.Outputs.Select(output => new WorkflowOutputDto(
                output.Name,
                output.ModelPath,
                output.From)).ToList(),
            package.Models.Select(model => new WorkflowModelDto(
                model.Id,
                model.Name,
                model.Version,
                model.Kind.ToString().ToLowerInvariant(),
                model.Description,
                model.SourcePath,
                model.Fields.Select(field => new WorkflowModelFieldDto(
                    field.Name,
                    field.Type.ToString().ToLowerInvariant(),
                    field.Required,
                    field.Description,
                    field.Reference,
                    field.Items is null
                        ? null
                        : new WorkflowModelArrayItemDto(
                            field.Items.Type.ToString().ToLowerInvariant(),
                            field.Items.Reference),
                    new Dictionary<string, string>(
                        field.Constraints,
                        StringComparer.Ordinal))).ToList())).ToList(),
            package.Steps.Select(step => new WorkflowStepDto(
                step.Id,
                step.TypeId,
                step.TypeVersion,
                step.Description,
                new Dictionary<string, string>(
                    step.Metadata,
                    StringComparer.Ordinal),
                new Dictionary<string, string>(
                    step.Configuration,
                    StringComparer.Ordinal),
                step.Inputs.Select(input => new WorkflowStepInputDto(
                    input.Name,
                    input.ModelPath,
                    input.From)).ToList(),
                step.Outputs.Select(output => new WorkflowStepOutputDto(
                    output.Name,
                    output.ModelPath)).ToList(),
                step.DependsOn.ToList(),
                step.When,
                step.ServiceKind,
                step.Operation)).ToList(),
            now,
            now,
            additionalFiles);
    }

    /// <summary>Creates the API shape of a stored draft.</summary>
    public static WorkflowBuilderDraftDto ToDto(
        WorkflowBuilderDraftRecord record,
        IReadOnlyList<string> publishedVersions) => new(
            record.DraftId,
            record.Schema,
            record.Id,
            record.Name,
            record.Version,
            record.Description,
            record.Category,
            record.Subcategory,
            record.Metadata,
            record.RequiredCapabilities,
            record.Inputs,
            record.Outputs,
            record.Models,
            record.Steps,
            record.CreatedAt,
            record.UpdatedAt,
            publishedVersions);

    /// <summary>Maps loader diagnostics to builder diagnostics without losing step or model context.</summary>
    public static IReadOnlyList<WorkflowBuilderDiagnosticDto> MapDiagnostics(
        IEnumerable<WorkflowDiagnostic> diagnostics,
        IReadOnlyDictionary<string, string> modelIdByPath,
        IReadOnlyCollection<string> stepIds)
    {
        var knownSteps = stepIds.ToHashSet(StringComparer.Ordinal);
        return diagnostics.Select(diagnostic =>
        {
            var mention = StepMention.Match(diagnostic.Message);
            var stepId = mention.Success && knownSteps.Contains(mention.Groups[1].Value)
                ? mention.Groups[1].Value
                : null;
            var modelId = diagnostic.File is not null
                && modelIdByPath.TryGetValue(diagnostic.File, out var found)
                    ? found
                    : null;
            return new WorkflowBuilderDiagnosticDto(
                diagnostic.Code,
                "error",
                diagnostic.Message,
                stepId,
                modelId,
                diagnostic.File);
        }).ToArray();
    }

    private static bool HasAllowedExtension(string path) =>
        AllowedExtensions.Contains(Path.GetExtension(path));

    private static string? RewriteModel(
        string? model,
        IReadOnlyDictionary<string, string> rewrites)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        var normalized = NormalizePackagePath(model) ?? model.Trim();
        return rewrites.TryGetValue(normalized, out var effective)
            ? effective
            : model.Trim();
    }

    private static string FallbackModelPath(
        WorkflowModelDto model,
        int index,
        HashSet<string> usedPaths)
    {
        var derived = DerivedModelPath(model);
        var candidate = derived;
        if (candidate is null
            || !HasAllowedExtension(candidate)
            || usedPaths.Contains(candidate))
        {
            candidate = $"models/model-{index + 1}.yaml";
        }

        var suffix = 2;
        while (usedPaths.Contains(candidate))
        {
            candidate = $"models/model-{index + 1}-{suffix}.yaml";
            suffix++;
        }

        return candidate;
    }

    private static string? DerivedModelPath(WorkflowModelDto model)
    {
        if (string.IsNullOrWhiteSpace(model.Id)
            || !WorkflowContractRules.IsSlug(model.Id.Trim()))
        {
            return null;
        }

        return $"models/{model.Id.Trim()}.yaml";
    }

    private static void ScanSecrets(
        WorkflowBuilderDraftRecord draft,
        List<WorkflowBuilderDiagnosticDto> issues)
    {
        foreach (var key in draft.Metadata.Keys)
        {
            if (SensitiveKey.IsMatch(key))
            {
                issues.Add(new(
                    "builder.credential-field",
                    "error",
                    $"Metadata key '{key}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                    File: ManifestFileName));
            }
        }

        foreach (var model in draft.Models)
        {
            foreach (var field in model.Fields)
            {
                if (SensitiveKey.IsMatch(field.Name ?? string.Empty))
                {
                    issues.Add(new(
                        "builder.credential-field",
                        "error",
                        $"Model '{model.Id}' field '{field.Name}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                        ModelId: WorkflowBuilderNormalization.NullIfBlank(model.Id),
                        File: WorkflowBuilderNormalization.NullIfBlank(model.Path)));
                    continue;
                }

                foreach (var key in field.Constraints.Keys)
                {
                    if (SensitiveKey.IsMatch(key))
                    {
                        issues.Add(new(
                            "builder.credential-field",
                            "error",
                            $"Model '{model.Id}' field '{field.Name}' constraint '{key}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                            ModelId: WorkflowBuilderNormalization.NullIfBlank(model.Id),
                            File: WorkflowBuilderNormalization.NullIfBlank(model.Path)));
                    }
                }
            }
        }

        foreach (var step in draft.Steps)
        {
            foreach (var key in step.Metadata.Keys.Concat(step.Configuration.Keys))
            {
                if (SensitiveKey.IsMatch(key))
                {
                    issues.Add(new(
                        "builder.credential-field",
                        "error",
                        $"Step '{step.Id}' field '{key}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                        StepId: WorkflowBuilderNormalization.NullIfBlank(step.Id),
                        File: ManifestFileName));
                }
            }
        }
    }

    private static void WriteAdditionalFiles(
        WorkflowBuilderDraftRecord draft,
        string destination,
        IReadOnlyCollection<string> modelPaths,
        List<WorkflowBuilderDiagnosticDto> issues)
    {
        if (draft.AdditionalFiles is null || draft.AdditionalFiles.Count == 0)
        {
            return;
        }

        var reserved = new HashSet<string>(
            modelPaths,
            StringComparer.OrdinalIgnoreCase)
        {
            ManifestFileName,
        };
        foreach (var pair in draft.AdditionalFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var relative = NormalizePackagePath(pair.Key);
            if (relative is null || !HasAllowedExtension(relative))
            {
                issues.Add(new(
                    "builder.extra-file-invalid",
                    "error",
                    $"Package file '{pair.Key}' must be a safe YAML, Markdown, JSON or text path.",
                    File: pair.Key));
                continue;
            }

            if (reserved.Contains(relative))
            {
                continue;
            }

            WriteText(destination, relative, pair.Value ?? string.Empty);
        }
    }

}
