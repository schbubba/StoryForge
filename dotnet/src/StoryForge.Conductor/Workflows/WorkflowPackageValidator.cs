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
        ValidateOutputs(package, modelsByPath, stepsById, diagnostics);
        ValidateDependencies(package.Steps, stepsById, diagnostics);
        ValidateBundleApproval(stepsById, diagnostics);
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
        ValidateClassification(package, diagnostics);
    }

    private static void ValidateClassification(
        WorkflowPackage package,
        List<WorkflowDiagnostic> diagnostics)
    {
        ValidateClassificationSlug(package.Category, "category", diagnostics);
        ValidateClassificationSlug(package.Subcategory, "subcategory", diagnostics);
        if (package.Subcategory is not null && package.Category is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.MetadataInvalid,
                "Workflow subcategory requires a category.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateClassificationSlug(
        string? value,
        string label,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (value is null || WorkflowContractRules.IsSlug(value))
        {
            return;
        }

        WorkflowValidatorSupport.Add(
            diagnostics,
            WorkflowDiagnosticCodes.MetadataInvalid,
            $"Workflow {label} '{value}' must be a lowercase slug of at most "
            + $"{WorkflowPackageConstants.MaxIdLength} characters.",
            WorkflowPackageConstants.ManifestFileName);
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

    private static void ValidateOutputs(
        WorkflowPackage package,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (package.Outputs.Count > 0
            && package.Schema != WorkflowPackageConstants.WorkflowSchemaV2)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.InvalidPackage,
                "Workflow outputs need schema 'storyforge.workflow/v2'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in package.Outputs)
        {
            if (string.IsNullOrWhiteSpace(output.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.InvalidPackage,
                    "A workflow output needs a name.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (!names.Add(output.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.InvalidPackage,
                    $"Workflow output '{output.Name}' is declared more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (!modelsByPath.ContainsKey(output.ModelPath))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.ModelMissing,
                    $"Workflow output '{output.Name}' references missing model "
                    + $"'{output.ModelPath}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (output.From.StartsWith("inputs.", StringComparison.Ordinal))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Workflow output '{output.Name}' must read a step output, not a "
                    + $"workflow input '{output.From}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            var dot = output.From.IndexOf('.', StringComparison.Ordinal);
            if (dot <= 0 || dot == output.From.Length - 1)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Workflow output '{output.Name}' must read '<step>.<output>'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            var sourceId = output.SourceStep;
            var sourceOutput = output.SourceOutput;
            if (!stepsById.TryGetValue(sourceId, out var source))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Workflow output '{output.Name}' references missing step '{sourceId}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            var sourcePort = source.Outputs.FirstOrDefault(
                item => string.Equals(item.Name, sourceOutput, StringComparison.Ordinal));
            if (sourcePort is null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Workflow output '{output.Name}' references missing output '{output.From}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (!string.Equals(output.ModelPath, sourcePort.ModelPath, StringComparison.Ordinal))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionModel,
                    $"Workflow output '{output.Name}' declares model '{output.ModelPath}', "
                    + $"but '{output.From}' uses '{sourcePort.ModelPath}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }
    }

    private static void ValidateBundleApproval(
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        List<WorkflowDiagnostic> diagnostics)
    {
        foreach (var bundle in stepsById.Values.Where(step =>
            step.TypeId == "bundle.package" && step.TypeVersion == "1.0.0"))
        {
            var approvals = Dependencies(bundle, stepsById)
                .Select(id => stepsById[id])
                .Where(step => step.TypeId == "human.approval"
                    && step.TypeVersion == "1.0.0")
                .ToArray();
            if (approvals.Length == 0)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{bundle.Id}' packages files but does not depend on a "
                    + "human.approval step.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            var bundled = bundle.Inputs
                .Where(input => input.From is not null)
                .Select(input => input.From!)
                .ToHashSet(StringComparer.Ordinal);
            var named = approvals
                .SelectMany(approval => approval.Inputs)
                .Where(input => input.From is not null)
                .Select(input => input.From!)
                .ToHashSet(StringComparer.Ordinal);
            if (!bundled.IsSubsetOf(named))
            {
                var missing = bundled
                    .Except(named)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray();
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{bundle.Id}' packages {string.Join(", ", missing)}, but no "
                    + "approval it depends on names them.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            foreach (var approval in approvals)
            {
                if (!approval.Configuration.TryGetValue("reviseStep", out var reviseStep)
                    || string.IsNullOrWhiteSpace(reviseStep))
                {
                    continue;
                }

                var reset = ResetClosure(reviseStep.Trim(), stepsById);
                var stale = approval.Inputs
                    .Where(input => input.From is not null && bundled.Contains(input.From))
                    .Select(input => SourceStep(input.From!))
                    .Where(source => source is not null && !reset.Contains(source))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(source => source, StringComparer.Ordinal)
                    .ToArray();
                if (stale.Length > 0)
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepInvalid,
                        $"Step '{approval.Id}' names {string.Join(", ", stale)}, but its "
                        + "reviseStep does not re-run them.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }
    }

    private static string? SourceStep(string from) =>
        from.StartsWith("inputs.", StringComparison.Ordinal)
            ? null
            : from.Split('.')[0];

    private static HashSet<string> ResetClosure(
        string reviseStep,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById)
    {
        var reset = new HashSet<string>(StringComparer.Ordinal) { reviseStep };
        var queue = new Queue<string>([reviseStep]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var step in stepsById.Values)
            {
                if (step.DependsOn.Contains(current, StringComparer.Ordinal)
                    && reset.Add(step.Id))
                {
                    queue.Enqueue(step.Id);
                }
            }
        }

        return reset;
    }

    private static IEnumerable<string> Dependencies(
        WorkflowStepDefinition step,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(step.DependsOn);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id) || !stepsById.TryGetValue(id, out var dependency))
            {
                continue;
            }

            yield return id;
            foreach (var next in dependency.DependsOn)
            {
                queue.Enqueue(next);
            }
        }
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
