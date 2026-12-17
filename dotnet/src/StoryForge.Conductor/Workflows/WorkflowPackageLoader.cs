using StoryForge.Core.Workflows;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace StoryForge.Conductor.Workflows;

/// <summary>
/// Discovers and loads portable workflow packages. A package is a directory
/// with a workflow.yaml manifest and package-relative model files.
/// </summary>
public sealed class WorkflowPackageLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(HyphenatedNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private readonly WorkflowPackageValidator _validator;
    private readonly WorkflowStepTypeCatalog _stepTypes;

    /// <summary>Creates a loader that accepts the supplied contracts.</summary>
    public WorkflowPackageLoader(
        WorkflowStepTypeCatalog stepTypes,
        WorkflowCapabilityCatalog? capabilities = null)
    {
        ArgumentNullException.ThrowIfNull(stepTypes);
        _stepTypes = stepTypes;
        _validator = new WorkflowPackageValidator(
            stepTypes,
            capabilities ?? WorkflowCapabilityCatalog.Platform);
    }

    /// <summary>The step contracts this loader validates against.</summary>
    public WorkflowStepTypeCatalog StepTypes => _stepTypes;

    /// <summary>Loads and validates one package directory.</summary>
    public WorkflowPackageLoadResult Load(string packageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);

        var diagnostics = new List<WorkflowDiagnostic>();
        var root = Path.GetFullPath(packageDirectory);
        var manifestPath = Path.Combine(root, WorkflowPackageConstants.ManifestFileName);
        try
        {
            foreach (var file in WorkflowPackageRules.FindDisallowedFiles(root))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.FileNotAllowed,
                    $"Package file '{file}' is not a YAML, Markdown, JSON or text file.",
                    file));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.InvalidPackage,
                $"Cannot read package contents: {exception.Message}",
                WorkflowPackageConstants.ManifestFileName));
        }

        if (!File.Exists(manifestPath))
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.ManifestMissing,
                $"Package manifest '{WorkflowPackageConstants.ManifestFileName}' was not found.",
                WorkflowPackageConstants.ManifestFileName));
            return new(null, diagnostics);
        }

        if (!WorkflowPackageRules.IsContainedFile(root, manifestPath))
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.InvalidPackage,
                "Package manifest resolves outside the package.",
                WorkflowPackageConstants.ManifestFileName));
            return new(null, diagnostics);
        }

        WorkflowYaml? manifest;
        try
        {
            manifest = Deserializer.Deserialize<WorkflowYaml>(File.ReadAllText(manifestPath));
        }
        catch (Exception exception) when (
            exception is YamlException or IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.InvalidYaml,
                $"The package manifest is not valid YAML: {exception.Message}",
                WorkflowPackageConstants.ManifestFileName));
            return new(null, diagnostics);
        }

        if (manifest is null)
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.InvalidYaml,
                "The package manifest is empty.",
                WorkflowPackageConstants.ManifestFileName));
            return new(null, diagnostics);
        }

        var inputs = LoadInputs(manifest.Inputs, diagnostics);
        var outputs = LoadOutputs(manifest.Outputs, diagnostics);
        var models = LoadModels(root, manifest.Models, diagnostics);
        var steps = LoadSteps(manifest.Steps, diagnostics);
        var package = new WorkflowPackage(
            root,
            manifest.Schema ?? string.Empty,
            manifest.Id?.Trim() ?? string.Empty,
            manifest.Name?.Trim() ?? string.Empty,
            manifest.Version?.Trim() ?? string.Empty,
            manifest.Description?.Trim() ?? string.Empty,
            manifest.Runtime?.Contract?.Trim() ?? string.Empty,
            manifest.Requirements?.Capabilities?
                .Where(capability => !string.IsNullOrWhiteSpace(capability))
                .Select(capability => capability.Trim())
                .ToArray() ?? [],
            inputs,
            outputs,
            models,
            steps,
            LoadMetadata(manifest.Metadata),
            manifest.Category?.Trim(),
            manifest.Subcategory?.Trim());

        _validator.Validate(package, diagnostics);
        return diagnostics.Count == 0
            ? new(package, [])
            : new(null, diagnostics);
    }

    /// <summary>
    /// Finds every immediate child directory as a package, or accepts the
    /// configured directory itself as one package.
    /// </summary>
    public WorkflowPackageDiscoveryResult Discover(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var diagnostics = new List<WorkflowDiagnostic>();
        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.DiscoveryFailed,
                $"Workflow package directory '{root}' does not exist."));
            return new([], diagnostics);
        }

        var candidates = new List<string>();
        if (File.Exists(Path.Combine(root, WorkflowPackageConstants.ManifestFileName)))
        {
            candidates.Add(root);
        }
        else
        {
            try
            {
                candidates.AddRange(Directory
                    .EnumerateDirectories(root)
                    .OrderBy(path => path, StringComparer.Ordinal));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.DiscoveryFailed,
                    $"Cannot read workflow package directory '{root}': {exception.Message}"));
                return new([], diagnostics);
            }
        }

        var packages = new List<WorkflowPackage>();
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            var packagePath = Relative(root, candidate);
            var result = Load(candidate);
            diagnostics.AddRange(result.Diagnostics.Select(diagnostic =>
                diagnostic.Package is null
                    ? diagnostic with { Package = packagePath }
                    : diagnostic));
            if (!result.IsValid)
            {
                continue;
            }

            var package = result.Package!;
            var identity = package.Id + "@" + package.Version;
            if (!identities.Add(identity))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.DuplicatePackage,
                    $"Package '{identity}' is declared more than once; '{packagePath}' was ignored.",
                    Package: packagePath));
                continue;
            }

            packages.Add(package);
        }

        return new(packages, diagnostics);
    }

    private static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return string.IsNullOrEmpty(relative) ? "." : relative.Replace('\\', '/');
    }

    private static IReadOnlyDictionary<string, string> LoadMetadata(
        Dictionary<string, string>? metadata)
    {
        var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in metadata ?? [])
        {
            loaded[pair.Key] = pair.Value ?? string.Empty;
        }

        return loaded;
    }

    private static List<WorkflowInputDefinition> LoadInputs(
        List<InputYaml>? inputs,
        List<WorkflowDiagnostic> diagnostics)
    {
        var loaded = new List<WorkflowInputDefinition>();
        foreach (var input in inputs ?? [])
        {
            if (input is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.InvalidPackage,
                    "A workflow input entry must not be null.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            var name = input.Name?.Trim() ?? string.Empty;
            var modelPath = WorkflowPackageRules.NormalizeRelativePath(input.Model);
            if (string.IsNullOrWhiteSpace(name) || modelPath is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.InvalidPackage,
                    $"Workflow input '{input.Name}' needs a name and a package-relative model path.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            loaded.Add(new(
                name,
                modelPath,
                input.Required,
                input.Description?.Trim()));
        }

        return loaded;
    }

    private static List<WorkflowOutputDefinition> LoadOutputs(
        List<WorkflowOutputYaml>? outputs,
        List<WorkflowDiagnostic> diagnostics)
    {
        var loaded = new List<WorkflowOutputDefinition>();
        foreach (var output in outputs ?? [])
        {
            if (output is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.InvalidPackage,
                    "A workflow output entry must not be null.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            var name = output.Name?.Trim() ?? string.Empty;
            var modelPath = WorkflowPackageRules.NormalizeRelativePath(output.Model);
            if (string.IsNullOrWhiteSpace(name)
                || modelPath is null
                || string.IsNullOrWhiteSpace(output.From))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.InvalidPackage,
                    $"Workflow output '{output.Name}' needs a name, a package-relative model path and a from source.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            loaded.Add(new(name, modelPath, output.From.Trim()));
        }

        return loaded;
    }

    private static List<WorkflowModelDefinition> LoadModels(
        string root,
        List<ModelReferenceYaml>? references,
        List<WorkflowDiagnostic> diagnostics)
    {
        var models = new List<WorkflowModelDefinition>();
        foreach (var reference in references ?? [])
        {
            if (reference is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    "A model entry must not be null.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            var relativePath = WorkflowPackageRules.NormalizeRelativePath(reference.Path);
            if (relativePath is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    "A model path must be a non-empty package-relative path.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(Path.Combine(
                    root,
                    relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    $"Model path '{relativePath}' cannot be resolved: {exception.Message}",
                    relativePath));
                continue;
            }

            if (!File.Exists(fullPath))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelMissing,
                    $"Model file '{relativePath}' was not found.",
                    relativePath));
                continue;
            }

            if (!WorkflowPackageRules.IsContainedFile(root, fullPath))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    $"Model file '{relativePath}' resolves outside the package.",
                    relativePath));
                continue;
            }

            ModelYaml? yaml;
            try
            {
                yaml = Deserializer.Deserialize<ModelYaml>(File.ReadAllText(fullPath));
            }
            catch (Exception exception) when (
                exception is YamlException or IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    $"Model file '{relativePath}' is not valid YAML: {exception.Message}",
                    relativePath));
                continue;
            }

            if (yaml is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    $"Model file '{relativePath}' is empty.",
                    relativePath));
                continue;
            }

            if (yaml.Schema != WorkflowPackageConstants.DataModelSchema)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    $"Model schema must be '{WorkflowPackageConstants.DataModelSchema}'.",
                    relativePath));
            }

            if (!Enum.TryParse<WorkflowDataKind>(yaml.Kind, true, out var kind))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.ModelInvalid,
                    $"Model kind '{yaml.Kind}' must be one of text, object or binary.",
                    relativePath));
                kind = WorkflowDataKind.Object;
            }

            var fields = new List<WorkflowModelField>();
            foreach (var field in yaml.Fields ?? [])
            {
                if (field is null)
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.ModelInvalid,
                        "A model field entry must not be null.",
                        relativePath));
                    continue;
                }

                if (!Enum.TryParse<WorkflowFieldType>(field.Type, true, out var fieldType))
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.ModelInvalid,
                        $"Field '{field.Name}' type '{field.Type}' is not supported.",
                        relativePath));
                    fieldType = WorkflowFieldType.String;
                }

                string? fieldReference = null;
                if (!string.IsNullOrWhiteSpace(field.Model))
                {
                    fieldReference = WorkflowPackageRules.NormalizeRelativePath(field.Model);
                    if (fieldReference is null)
                    {
                        diagnostics.Add(new(
                            WorkflowDiagnosticCodes.FieldReference,
                            $"Field '{field.Name}' model reference must be package-relative.",
                            relativePath));
                    }
                }

                fields.Add(new(
                    field.Name?.Trim() ?? string.Empty,
                    fieldType,
                    field.Required,
                    field.Description?.Trim(),
                    fieldReference,
                    LoadArrayItem(field, relativePath, diagnostics),
                    (field.Constraints ?? [])
                        .ToDictionary(
                            pair => pair.Key,
                            pair => pair.Value,
                            StringComparer.Ordinal)));
            }

            models.Add(new(
                yaml.Id?.Trim() ?? string.Empty,
                yaml.Name?.Trim() ?? string.Empty,
                yaml.Version?.Trim() ?? string.Empty,
                kind,
                yaml.Description?.Trim() ?? string.Empty,
                relativePath,
                fields));
        }

        return models;
    }

    private static WorkflowArrayItem? LoadArrayItem(
        FieldYaml field,
        string file,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (field.Items is null)
        {
            return null;
        }

        var typeName = field.Items.Type?.Trim();
        var model = field.Items.Model?.Trim();
        if (string.IsNullOrWhiteSpace(typeName) && string.IsNullOrWhiteSpace(model))
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.FieldInvalid,
                $"Field '{field.Name}' items must name a type or a model.",
                file));
            return null;
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            if (!string.IsNullOrWhiteSpace(typeName)
                && !string.Equals(typeName, "reference", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.FieldInvalid,
                    $"Field '{field.Name}' items has a model, so its type must be reference.",
                    file));
                return null;
            }

            var reference = WorkflowPackageRules.NormalizeRelativePath(model);
            if (reference is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.FieldReference,
                    $"Field '{field.Name}' items model must be package-relative.",
                    file));
                return null;
            }

            return new(WorkflowFieldType.Reference, reference);
        }

        if (!Enum.TryParse<WorkflowFieldType>(typeName, true, out var type)
            || type is not (
                WorkflowFieldType.String
                or WorkflowFieldType.Integer
                or WorkflowFieldType.Number
                or WorkflowFieldType.Boolean))
        {
            diagnostics.Add(new(
                WorkflowDiagnosticCodes.FieldInvalid,
                $"Field '{field.Name}' items type '{field.Items.Type}' is not supported.",
                file));
            return null;
        }

        return new(type, null);
    }

    private static List<WorkflowStepDefinition> LoadSteps(
        List<StepYaml>? steps,
        List<WorkflowDiagnostic> diagnostics)
    {
        var loaded = new List<WorkflowStepDefinition>();
        foreach (var step in steps ?? [])
        {
            if (step is null)
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.StepInvalid,
                    "A step entry must not be null.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            var id = step.Id?.Trim() ?? string.Empty;
            if (!WorkflowContractRules.IsSlug(id))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step id '{step.Id}' must be a lowercase slug.",
                    WorkflowPackageConstants.ManifestFileName));
                continue;
            }

            var uses = step.Uses?.Trim() ?? string.Empty;
            var separator = uses.LastIndexOf('@');
            var typeId = separator > 0 ? uses[..separator] : string.Empty;
            var typeVersion = separator > 0 ? uses[(separator + 1)..] : string.Empty;
            if (separator <= 0
                || !WorkflowContractRules.IsTypeId(typeId)
                || !WorkflowContractRules.IsVersion(typeVersion))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{id}' uses '{uses}', but the value must be '<type>@<version>'.",
                    WorkflowPackageConstants.ManifestFileName));
            }

            if (string.IsNullOrWhiteSpace(step.Description))
            {
                diagnostics.Add(new(
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{id}' needs a description.",
                    WorkflowPackageConstants.ManifestFileName));
            }

            var inputs = new List<WorkflowStepInput>();
            foreach (var input in step.Inputs ?? [])
            {
                if (input is null)
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Step '{id}' has a null input entry.",
                        WorkflowPackageConstants.ManifestFileName));
                    continue;
                }

                var name = input.Name?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Step '{id}' has an input without a name.",
                        WorkflowPackageConstants.ManifestFileName));
                    continue;
                }

                var modelPath = WorkflowPackageRules.NormalizeRelativePath(input.Model);
                if (!string.IsNullOrWhiteSpace(input.Model) && modelPath is null)
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Input '{name}' of step '{id}' has an invalid model path.",
                        WorkflowPackageConstants.ManifestFileName));
                }

                inputs.Add(new(name, modelPath, input.From?.Trim()));
            }

            var outputs = new List<WorkflowStepOutput>();
            foreach (var output in step.Outputs ?? [])
            {
                if (output is null)
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Step '{id}' has a null output entry.",
                        WorkflowPackageConstants.ManifestFileName));
                    continue;
                }

                var name = output.Name?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Step '{id}' has an output without a name.",
                        WorkflowPackageConstants.ManifestFileName));
                    continue;
                }

                var modelPath = WorkflowPackageRules.NormalizeRelativePath(output.Model);
                if (modelPath is null)
                {
                    diagnostics.Add(new(
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Output '{name}' of step '{id}' needs a package-relative model path.",
                        WorkflowPackageConstants.ManifestFileName));
                }

                outputs.Add(new(name, modelPath ?? string.Empty));
            }

            loaded.Add(new(
                id,
                typeId,
                typeVersion,
                step.Description?.Trim() ?? string.Empty,
                (step.Config ?? [])
                    .ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value,
                        StringComparer.Ordinal),
                inputs,
                outputs,
                (step.DependsOn ?? [])
                    .Where(dependency => !string.IsNullOrWhiteSpace(dependency))
                    .Select(dependency => dependency.Trim())
                    .ToArray(),
                LoadMetadata(step.Metadata),
                string.IsNullOrWhiteSpace(step.When) ? null : step.When.Trim(),
                string.IsNullOrWhiteSpace(step.ServiceKind) ? null : step.ServiceKind.Trim(),
                string.IsNullOrWhiteSpace(step.Operation) ? null : step.Operation.Trim()));
        }

        return loaded;
    }
}
