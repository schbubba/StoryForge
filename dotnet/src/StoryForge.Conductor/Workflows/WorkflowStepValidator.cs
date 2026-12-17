using System.Text.RegularExpressions;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

internal static class WorkflowStepValidator
{
    private static readonly Regex PlaceholderPattern = new(
        "\\{\\{([A-Za-z_][A-Za-z0-9_-]*(?:\\.[A-Za-z0-9_-]+)*)\\}\\}",
        RegexOptions.CultureInvariant);

    public static void Validate(
        WorkflowStepDefinition step,
        WorkflowStepTypeDefinition type,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        IReadOnlyDictionary<string, WorkflowInputDefinition> inputsByName,
        List<WorkflowDiagnostic> diagnostics)
    {
        var inputPorts = type.Inputs.ToDictionary(port => port.Name, StringComparer.Ordinal);
        var outputPorts = type.Outputs.ToDictionary(port => port.Name, StringComparer.Ordinal);
        var inputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in step.Inputs)
        {
            if (!inputNames.Add(input.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{step.Id}' declares input '{input.Name}' more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (!inputPorts.TryGetValue(input.Name, out var port))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortUnknown,
                    $"Step '{step.Id}' input '{input.Name}' is not declared by '{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (input.ModelPath is null && input.From is null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{step.Id}' input '{input.Name}' must name a model, an upstream output, or both.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (input.ModelPath is not null)
            {
                ValidateModelInput(step, input, port, modelsByPath, diagnostics);
            }

            if (input.From is not null)
            {
                ValidateConnection(
                    step,
                    input,
                    port,
                    modelsByPath,
                    stepsById,
                    inputsByName,
                    diagnostics);
            }
        }

        foreach (var required in inputPorts.Values.Where(port => port.Required))
        {
            if (!inputNames.Contains(required.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortMissing,
                    $"Step '{step.Id}' needs input '{required.Name}' for '{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        var outputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in step.Outputs)
        {
            if (!outputNames.Add(output.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{step.Id}' declares output '{output.Name}' more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (!outputPorts.TryGetValue(output.Name, out var port))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortUnknown,
                    $"Step '{step.Id}' output '{output.Name}' is not declared by "
                    + $"'{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            ValidateModelOutput(step, output, port, modelsByPath, diagnostics);
        }

        foreach (var required in outputPorts.Values.Where(port => port.Required))
        {
            if (!outputNames.Contains(required.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortMissing,
                    $"Step '{step.Id}' needs output '{required.Name}' for '{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        ValidateConfiguration(step, type, diagnostics);
        ValidateService(step, type, diagnostics);
        if (string.Equals(type.Id, "evaluate", StringComparison.Ordinal)
            && string.Equals(type.Version, "1.0.0", StringComparison.Ordinal))
        {
            WorkflowEvaluationValidator.Validate(
                step,
                modelsByPath,
                stepsById,
                diagnostics);
        }

        if (string.Equals(type.Id, "foreach.apply", StringComparison.Ordinal)
            && string.Equals(type.Version, "1.0.0", StringComparison.Ordinal))
        {
            ValidateForeachApply(step, diagnostics);
        }

        ValidateWhen(step, stepsById, modelsByPath, diagnostics);
        WorkflowValidatorSupport.ValidateMetadata(
            step.Metadata,
            $"Step '{step.Id}'",
            WorkflowPackageConstants.ManifestFileName,
            diagnostics);
    }

    private static void ValidateForeachApply(
        WorkflowStepDefinition step,
        List<WorkflowDiagnostic> diagnostics)
    {
        var operation = step.Configuration.TryGetValue("operation", out var raw)
            ? raw?.Trim() ?? string.Empty
            : string.Empty;
        if (!string.Equals(operation, "select", StringComparison.Ordinal)
            && !string.Equals(operation, "template", StringComparison.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'operation' must be 'select' or 'template'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (operation == "select"
            && (!step.Configuration.TryGetValue("fields", out var fields)
                || string.IsNullOrWhiteSpace(fields)))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'fields' is required when operation is 'select'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (operation == "template"
            && (!step.Configuration.TryGetValue("template", out var template)
                || string.IsNullOrWhiteSpace(template)))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'template' is required when operation is 'template'.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateService(
        WorkflowStepDefinition step,
        WorkflowStepTypeDefinition type,
        List<WorkflowDiagnostic> diagnostics)
    {
        var hasServiceKind = !string.IsNullOrWhiteSpace(step.ServiceKind);
        var hasOperation = !string.IsNullOrWhiteSpace(step.Operation);
        if (!hasServiceKind && !hasOperation)
        {
            return;
        }

        if (type.ServiceKindPrefix is null || type.Operation is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' uses '{type.Id}@{type.Version}', so it cannot declare serviceKind or operation.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (!hasServiceKind || !hasOperation)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' must declare both serviceKind and operation together.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        var serviceKind = step.ServiceKind!;
        var prefix = type.ServiceKindPrefix + ":";
        var definitionId = serviceKind.StartsWith(prefix, StringComparison.Ordinal)
            ? serviceKind[prefix.Length..]
            : string.Empty;
        if (definitionId.Length == 0 || !WorkflowContractRules.IsSlug(definitionId))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' serviceKind '{serviceKind}' must be '{prefix}<integration-id>'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (!string.Equals(step.Operation, type.Operation, StringComparison.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' operation '{step.Operation}' must be '{type.Operation}' for '{type.Id}@{type.Version}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateModelInput(
        WorkflowStepDefinition step,
        WorkflowStepInput input,
        WorkflowPortDefinition port,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!modelsByPath.TryGetValue(input.ModelPath!, out var model))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepModelMissing,
                $"Step '{step.Id}' input '{input.Name}' references missing model "
                + $"'{input.ModelPath}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (model.Kind != port.Kind)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepPortType,
                $"Step '{step.Id}' input '{input.Name}' needs {port.Kind} but model "
                + $"'{model.Id}' is {model.Kind}.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateConnection(
        WorkflowStepDefinition step,
        WorkflowStepInput input,
        WorkflowPortDefinition port,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        IReadOnlyDictionary<string, WorkflowInputDefinition> inputsByName,
        List<WorkflowDiagnostic> diagnostics)
    {
        var connection = input.From!;
        if (connection.StartsWith("inputs.", StringComparison.Ordinal))
        {
            var inputName = connection["inputs.".Length..];
            if (!inputsByName.TryGetValue(inputName, out var workflowInput))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Step '{step.Id}' input '{input.Name}' references missing workflow input "
                    + $"'{inputName}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
            else if (input.ModelPath is not null
                && !string.Equals(
                    input.ModelPath,
                    workflowInput.ModelPath,
                    StringComparison.Ordinal))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionModel,
                    $"Step '{step.Id}' input '{input.Name}' declares model "
                    + $"'{input.ModelPath}', but '{connection}' uses "
                    + $"'{workflowInput.ModelPath}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
            else if (input.ModelPath is null
                && modelsByPath.TryGetValue(workflowInput.ModelPath, out var inputModel)
                && inputModel.Kind != port.Kind)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortType,
                    $"Step '{step.Id}' input '{input.Name}' needs {port.Kind} but "
                    + $"'{connection}' is {inputModel.Kind}.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            return;
        }

        var dot = connection.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == connection.Length - 1)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' input '{input.Name}' must use '<step>.<output>'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        var sourceId = connection[..dot];
        var sourceOutput = connection[(dot + 1)..];
        if (!stepsById.TryGetValue(sourceId, out var source))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' input '{input.Name}' references missing step '{sourceId}'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        var sourcePort = source.Outputs.FirstOrDefault(
            output => output.Name == sourceOutput);
        if (sourcePort is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' input '{input.Name}' references missing output "
                + $"'{connection}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (input.ModelPath is not null
            && !string.Equals(
                input.ModelPath,
                sourcePort.ModelPath,
                StringComparison.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionModel,
                $"Step '{step.Id}' input '{input.Name}' declares model "
                + $"'{input.ModelPath}', but '{connection}' uses '{sourcePort.ModelPath}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (input.ModelPath is null
            && modelsByPath.TryGetValue(sourcePort.ModelPath, out var sourceModel)
            && sourceModel.Kind != port.Kind)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepPortType,
                $"Step '{step.Id}' input '{input.Name}' needs {port.Kind} but "
                + $"'{connection}' is {sourceModel.Kind}.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (!step.DependsOn.Contains(sourceId, StringComparer.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionDependency,
                $"Step '{step.Id}' reads '{connection}' but does not depend on '{sourceId}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateModelOutput(
        WorkflowStepDefinition step,
        WorkflowStepOutput output,
        WorkflowPortDefinition port,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!modelsByPath.TryGetValue(output.ModelPath, out var model))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepModelMissing,
                $"Step '{step.Id}' output '{output.Name}' references missing model "
                + $"'{output.ModelPath}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (model.Kind != port.Kind)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepPortType,
                $"Step '{step.Id}' output '{output.Name}' needs {port.Kind} but model "
                + $"'{model.Id}' is {model.Kind}.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateWhen(
        WorkflowStepDefinition step,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (step.When is null)
        {
            return;
        }

        if (!WorkflowWhenCondition.TryParse(step.When, out var condition, out var error))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepInvalid,
                $"Step '{step.Id}' condition '{step.When}' {error}",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (!stepsById.TryGetValue(condition!.SourceStep, out var source))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' condition reads missing step '{condition.SourceStep}'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (!step.DependsOn.Contains(condition.SourceStep, StringComparer.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionDependency,
                $"Step '{step.Id}' condition reads '{condition.SourceStep}' but does not "
                + $"depend on '{condition.SourceStep}'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        var output = source.Outputs.FirstOrDefault(item =>
            string.Equals(item.Name, condition.SourceOutput, StringComparison.Ordinal));
        if (output is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' condition reads missing output "
                + $"'{condition.SourceStep}.{condition.SourceOutput}'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        ValidateWhenPath(step, condition, output, modelsByPath, diagnostics);
    }

    private static void ValidateWhenPath(
        WorkflowStepDefinition step,
        WorkflowWhenCondition condition,
        WorkflowStepOutput output,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (condition.Path is null
            || !modelsByPath.TryGetValue(output.ModelPath, out var model))
        {
            return;
        }

        var segments = condition.Path.Split('.');
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            var last = index == segments.Length - 1;
            if (model.Kind != WorkflowDataKind.Object)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Step '{step.Id}' condition path '{condition.Path}' goes through "
                    + $"non-object model '{model.Id}'.",
                    WorkflowPackageConstants.ManifestFileName);
                return;
            }

            var field = model.Fields.FirstOrDefault(item =>
                string.Equals(item.Name, segment, StringComparison.Ordinal));
            if (field is null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Step '{step.Id}' condition path '{condition.Path}' names field "
                    + $"'{segment}', which model '{model.Id}' does not declare.",
                    WorkflowPackageConstants.ManifestFileName);
                return;
            }

            if (last)
            {
                return;
            }

            if (field.Type == WorkflowFieldType.Reference)
            {
                if (field.Reference is null
                    || !modelsByPath.TryGetValue(field.Reference, out model))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' uses a "
                        + $"missing model reference.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                continue;
            }

            if (field.Type == WorkflowFieldType.Array)
            {
                if (!int.TryParse(
                    segments[index + 1],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out _))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' needs an "
                        + $"array index after '{segment}'.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                index++;
                if (index == segments.Length - 1)
                {
                    return;
                }

                if (field.Items?.Reference is not { } itemReference)
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' continues "
                        + $"through array field '{field.Name}', which is not an object array.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                if (!modelsByPath.TryGetValue(itemReference, out model))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' uses a "
                        + $"missing model reference.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                continue;
            }

            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' condition path '{condition.Path}' continues "
                + $"through field '{field.Name}', which is not an object.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }
    }

    private static void ValidateConfiguration(
        WorkflowStepDefinition step,
        WorkflowStepTypeDefinition type,
        List<WorkflowDiagnostic> diagnostics)
    {
        var definitions = type.Configuration.ToDictionary(
            definition => definition.Name,
            StringComparer.Ordinal);
        foreach (var key in step.Configuration.Keys)
        {
            if (!definitions.ContainsKey(key))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigUnknown,
                    $"Step '{step.Id}' sets configuration '{key}', which "
                    + $"'{type.Id}@{type.Version}' does not declare.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        foreach (var definition in definitions.Values)
        {
            if (!step.Configuration.TryGetValue(definition.Name, out var value))
            {
                if (definition.Required)
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigMissing,
                        $"Step '{step.Id}' needs configuration '{definition.Name}'.",
                        WorkflowPackageConstants.ManifestFileName);
                }

                continue;
            }

            if (definition.Required && string.IsNullOrWhiteSpace(value))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigMissing,
                    $"Step '{step.Id}' configuration '{definition.Name}' must not be empty.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            var valid = definition.Type switch
            {
                WorkflowFieldType.String => true,
                WorkflowFieldType.Integer => WorkflowPackageRules.TryParseInteger(value, out _),
                WorkflowFieldType.Number => WorkflowPackageRules.TryParseNumber(value, out _),
                WorkflowFieldType.Boolean => bool.TryParse(value, out _),
                _ => false
            };

            if (!valid)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    $"Step '{step.Id}' configuration '{definition.Name}' must be "
                    + $"{definition.Type}.",
                    WorkflowPackageConstants.ManifestFileName);
            }
            else
            {
                double? number = definition.Type switch
                {
                    WorkflowFieldType.Integer
                        when WorkflowPackageRules.TryParseInteger(value, out var integer) => integer,
                    WorkflowFieldType.Number
                        when WorkflowPackageRules.TryParseNumber(value, out var real) => real,
                    _ => null,
                };
                if (number is { } parsed
                    && ((definition.Minimum is { } minimum && parsed < (double)minimum)
                        || (definition.Maximum is { } maximum && parsed > (double)maximum)))
                {
                    var range = definition.Minimum is { } low && definition.Maximum is { } high
                        ? $"between {low} and {high}"
                        : definition.Minimum is { } onlyLow
                            ? $"at least {onlyLow}"
                            : $"at most {definition.Maximum}";
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigType,
                        $"Step '{step.Id}' configuration '{definition.Name}' must be {range}.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }

        if (step.Configuration.TryGetValue("format", out var format)
            && !string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "text", StringComparison.OrdinalIgnoreCase))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'format' must be 'json' or 'text'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (step.Configuration.TryGetValue("template", out var template))
        {
            var templateInputs = string.Equals(type.Id, "foreach.apply", StringComparison.Ordinal)
                ? step.Inputs
                    .Where(input => string.Equals(input.Name, "context", StringComparison.Ordinal))
                    .Select(input => input.Name)
                : step.Inputs.Select(input => input.Name);
            var names = new HashSet<string>(
                step.Configuration.Keys.Concat(templateInputs),
                StringComparer.Ordinal);
            // Internal evaluation feedback is available to a retried step's
            // template without becoming a package input or data-model field.
            names.Add("feedback");
            foreach (var name in type.TemplateNames ?? [])
            {
                names.Add(name);
            }
            foreach (Match match in PlaceholderPattern.Matches(template))
            {
                var name = match.Groups[1].Value;
                var root = name.Split('.')[0];
                if (!names.Contains(root))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigUnknown,
                        "Step '" + step.Id + "' template placeholder '{{" + name
                        + "}}' names no configuration value or input.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }
    }
}
