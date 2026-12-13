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
        WorkflowValidatorSupport.ValidateMetadata(
            step.Metadata,
            $"Step '{step.Id}'",
            WorkflowPackageConstants.ManifestFileName,
            diagnostics);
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
            var names = new HashSet<string>(
                step.Configuration.Keys.Concat(step.Inputs.Select(input => input.Name)),
                StringComparer.Ordinal);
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
