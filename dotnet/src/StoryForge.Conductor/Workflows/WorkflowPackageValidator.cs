using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

internal sealed class WorkflowPackageValidator
{
    private readonly WorkflowStepTypeCatalog _stepTypes;
    private readonly WorkflowCapabilityCatalog _capabilities;

    public WorkflowPackageValidator(
        WorkflowStepTypeCatalog stepTypes,
        WorkflowCapabilityCatalog capabilities)
    {
        _stepTypes = stepTypes;
        _capabilities = capabilities;
    }

    public void Validate(WorkflowPackage package, List<WorkflowDiagnostic> diagnostics)
    {
        ValidateManifest(package, diagnostics);
        var capabilities = ValidateCapabilitiesList(package, diagnostics);
        var modelsByPath = ValidateModels(package, diagnostics);
        ValidateInputs(package, modelsByPath, diagnostics);
        var stepsById = ValidateSteps(package, modelsByPath, diagnostics);
        ValidateDependencies(package.Steps, stepsById, diagnostics);
        ValidateRuntimeRequirements(package, capabilities, diagnostics);
    }

    private static void ValidateManifest(
        WorkflowPackage package,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (package.Schema is not (
            WorkflowPackageConstants.WorkflowSchema
            or WorkflowPackageConstants.WorkflowSchemaV2))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                $"Manifest schema must be '{WorkflowPackageConstants.WorkflowSchema}' "
                + $"or '{WorkflowPackageConstants.WorkflowSchemaV2}'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (!WorkflowContractRules.IsSlug(package.Id))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                $"Workflow id '{package.Id}' must be a lowercase slug.",
                WorkflowPackageConstants.ManifestFileName);
        }

        WorkflowValidatorSupport.ValidateText(
            diagnostics,
            WorkflowDiagnosticCodes.InvalidPackage,
            package.Name,
            "workflow name",
            WorkflowPackageConstants.MaxNameLength,
            WorkflowPackageConstants.ManifestFileName);
        WorkflowValidatorSupport.ValidateText(
            diagnostics,
            WorkflowDiagnosticCodes.InvalidPackage,
            package.Description,
            "workflow description",
            WorkflowPackageConstants.MaxDescriptionLength,
            WorkflowPackageConstants.ManifestFileName);

        if (!WorkflowContractRules.IsVersion(package.Version))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                $"Workflow version '{package.Version}' must use major.minor.patch.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (package.RuntimeContract != WorkflowPackageConstants.RuntimeContract)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                $"Runtime contract must be '{WorkflowPackageConstants.RuntimeContract}'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        WorkflowValidatorSupport.ValidateMetadata(
            package.Metadata,
            "Workflow",
            WorkflowPackageConstants.ManifestFileName,
            diagnostics);
    }

    private HashSet<string> ValidateCapabilitiesList(
        WorkflowPackage package,
        List<WorkflowDiagnostic> diagnostics)
    {
        var capabilities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in package.RequiredCapabilities)
        {
            var separator = declaration.LastIndexOf('@');
            var id = separator > 0 ? declaration[..separator] : declaration;
            var version = separator > 0 ? declaration[(separator + 1)..] : null;
            if (!WorkflowContractRules.IsTypeId(id)
                || (version is not null && !WorkflowContractRules.IsVersion(version)))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.InvalidPackage,
                    $"Capability '{declaration}' must be '<capability>' or "
                    + "'<capability>@<version>'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            capabilities.Add(id);

            if (!_capabilities.Supports(id, version))
            {
                var supported = _capabilities.SupportedVersions(id);
                var detail = supported.Count == 0
                    ? "The platform does not support it."
                    : $"Supported versions: {string.Join(", ", supported)}.";
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.CapabilityUnsupported,
                    $"Capability '{declaration}' is not supported by this conductor. {detail}",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }
        }

        return capabilities;
    }

    private static Dictionary<string, WorkflowModelDefinition> ValidateModels(
        WorkflowPackage package,
        List<WorkflowDiagnostic> diagnostics)
    {
        var modelsByPath = new Dictionary<string, WorkflowModelDefinition>(StringComparer.Ordinal);
        var modelsById = new Dictionary<string, WorkflowModelDefinition>(StringComparer.Ordinal);
        foreach (var model in package.Models)
        {
            if (!modelsByPath.TryAdd(model.SourcePath, model))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ModelDuplicate,
                    $"Model path '{model.SourcePath}' is listed more than once.",
                    model.SourcePath);
            }

            if (!modelsById.TryAdd(model.Id, model))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ModelDuplicate,
                    $"Model id '{model.Id}' is declared more than once.",
                    model.SourcePath);
            }

            WorkflowModelValidator.Validate(model, diagnostics);
        }

        foreach (var model in package.Models)
        {
            WorkflowModelValidator.ValidateReferences(model, modelsByPath, diagnostics);
        }

        return modelsByPath;
    }

    private static void ValidateInputs(
        WorkflowPackage package,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in package.Inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.InvalidPackage,
                    "A workflow input needs a name.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (!names.Add(input.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.InvalidPackage,
                    $"Workflow input '{input.Name}' is declared more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (!modelsByPath.ContainsKey(input.ModelPath))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ModelMissing,
                    $"Workflow input '{input.Name}' references missing model '{input.ModelPath}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }
    }

    private Dictionary<string, WorkflowStepDefinition> ValidateSteps(
        WorkflowPackage package,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        var stepsById = new Dictionary<string, WorkflowStepDefinition>(StringComparer.Ordinal);
        foreach (var step in package.Steps)
        {
            if (!stepsById.TryAdd(step.Id, step))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepDuplicate,
                    $"Step id '{step.Id}' is declared more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        if (package.Steps.Count == 0)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                "A workflow must contain at least one step.",
                WorkflowPackageConstants.ManifestFileName);
        }

        var inputsByName = package.Inputs.ToDictionary(
            input => input.Name,
            StringComparer.Ordinal);
        foreach (var step in package.Steps)
        {
            if (!_stepTypes.TryGet(step.TypeId, step.TypeVersion, out var type))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepTypeUnsupported,
                    $"Step '{step.Id}' uses unsupported step type "
                    + $"'{step.TypeId}@{step.TypeVersion}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            WorkflowStepValidator.Validate(
                step,
                type,
                modelsByPath,
                stepsById,
                inputsByName,
                diagnostics);
        }

        return stepsById;
    }

    private void ValidateRuntimeRequirements(
        WorkflowPackage package,
        HashSet<string> capabilities,
        List<WorkflowDiagnostic> diagnostics)
    {
        var runtimes = package.Steps
            .Select(step => _stepTypes.TryGet(step.TypeId, step.TypeVersion, out var type)
                ? type.Execution.Runtime
                : null)
            .Where(runtime => runtime is not null)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(runtime => runtime, StringComparer.Ordinal)
            .ToArray();
        if (runtimes.Length > 1)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                $"A package must use one runtime; it uses {string.Join(", ", runtimes)}.",
                WorkflowPackageConstants.ManifestFileName);
        }

        foreach (var step in package.Steps)
        {
            if (!_stepTypes.TryGet(step.TypeId, step.TypeVersion, out var type))
            {
                continue;
            }

            foreach (var capability in type.Execution.Capabilities)
            {
                if (!capabilities.Contains(capability))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.CapabilityMissing,
                        $"Step '{step.Id}' needs capability '{capability}', so the package "
                        + "must declare it under requirements.capabilities.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }
    }

    private static void ValidateDependencies(
        IReadOnlyList<WorkflowStepDefinition> steps,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        List<WorkflowDiagnostic> diagnostics)
    {
        var unique = new Dictionary<string, WorkflowStepDefinition>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (!unique.TryAdd(step.Id, step))
            {
                continue;
            }

            foreach (var dependency in step.DependsOn.Distinct(StringComparer.Ordinal))
            {
                if (dependency == step.Id)
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepDependencyCycle,
                        $"Step '{step.Id}' depends on itself.",
                        WorkflowPackageConstants.ManifestFileName);
                    continue;
                }

                if (!stepsById.ContainsKey(dependency))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepDependencyMissing,
                        $"Step '{step.Id}' depends on missing step '{dependency}'.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }

        var indegree = unique.Keys.ToDictionary(
            id => id,
            _ => 0,
            StringComparer.Ordinal);
        var dependents = unique.Keys.ToDictionary(
            id => id,
            _ => new List<string>(),
            StringComparer.Ordinal);
        foreach (var step in unique.Values)
        {
            foreach (var dependency in step.DependsOn.Distinct(StringComparer.Ordinal))
            {
                if (!unique.ContainsKey(dependency) || dependency == step.Id)
                {
                    continue;
                }

                indegree[step.Id]++;
                dependents[dependency].Add(step.Id);
            }
        }

        var ready = new Queue<string>(indegree
            .Where(pair => pair.Value == 0)
            .Select(pair => pair.Key)
            .OrderBy(id => id, StringComparer.Ordinal));
        var processed = new HashSet<string>(StringComparer.Ordinal);
        while (ready.Count > 0)
        {
            var current = ready.Dequeue();
            if (!processed.Add(current))
            {
                continue;
            }

            foreach (var dependent in dependents[current])
            {
                indegree[dependent]--;
                if (indegree[dependent] == 0)
                {
                    ready.Enqueue(dependent);
                }
            }
        }

        var remaining = unique.Keys
            .Where(id => !processed.Contains(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        if (remaining.Length > 0)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepDependencyCycle,
                $"Steps form a dependency cycle: {string.Join(", ", remaining)}.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }
}
