using System.Text.Json.Nodes;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>
/// One ordered run over a validated package. The session resolves each step's
/// inputs, accepts its outputs and keeps the values a later step may read, so a
/// run can stop and resume between steps.
/// </summary>
public sealed class WorkflowRunSession
{
    private readonly WorkflowPackage _package;
    private readonly WorkflowStepTypeCatalog _stepTypes;
    private readonly Dictionary<string, WorkflowModelDefinition> _modelsByPath;
    private readonly Dictionary<string, JsonNode?> _values;
    private readonly Dictionary<string, Dictionary<string, JsonNode?>> _outputs =
        new(StringComparer.Ordinal);
    private readonly List<WorkflowStepDefinition> _ordered;

    /// <summary>Validates the run inputs and orders the package steps.</summary>
    public WorkflowRunSession(
        WorkflowPackage package,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        WorkflowStepTypeCatalog? stepTypes = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(inputs);

        _package = package;
        _stepTypes = stepTypes ?? WorkflowStepTypeCatalog.Platform;
        _modelsByPath = package.Models.ToDictionary(
            model => model.SourcePath,
            StringComparer.Ordinal);
        _values = new Dictionary<string, JsonNode?>(inputs, StringComparer.Ordinal);
        var diagnostics = ValidateInputs();
        diagnostics.AddRange(ValidateDirectStepInputs());
        _ordered = [];
        if (diagnostics.Count == 0)
        {
            if (TryOrder(package.Steps, out var ordered, out var orderError))
            {
                _ordered = ordered;
            }
            else
            {
                diagnostics.Add(orderError!);
            }
        }

        Diagnostics = diagnostics;
    }

    /// <summary>Input or ordering errors; a run with any of these cannot start.</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>The steps in dependency order.</summary>
    public IReadOnlyList<WorkflowStepDefinition> Steps => _ordered;

    /// <summary>Resolves one step request from the run inputs and earlier outputs.</summary>
    public WorkflowStepRequest CreateRequest(
        WorkflowStepDefinition step,
        string runId,
        string? provider,
        string? model,
        WorkflowEvaluationFeedback? feedback = null,
        string? connectionId = null,
        string? capabilityToken = null,
        int? attempt = null,
        string? projectId = null,
        string? traceId = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        var resolved = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var input in step.Inputs)
        {
            if (input.From is null)
            {
                resolved[input.Name] = _values.TryGetValue(input.Name, out var direct)
                    ? direct?.DeepClone()
                    : null;
                continue;
            }

            if (input.From.StartsWith("inputs.", StringComparison.Ordinal))
            {
                var name = input.From["inputs.".Length..];
                resolved[input.Name] = _values.TryGetValue(name, out var workflowValue)
                    ? workflowValue?.DeepClone()
                    : null;
                continue;
            }

            var dot = input.From.IndexOf('.', StringComparison.Ordinal);
            if (dot <= 0
                || !_outputs.TryGetValue(input.From[..dot], out var source)
                || !source.TryGetValue(input.From[(dot + 1)..], out var sourceValue))
            {
                resolved[input.Name] = null;
                continue;
            }

            resolved[input.Name] = sourceValue?.DeepClone();
        }

        // The step contract owns a configuration default. Fill it here so the
        // runtime reads one resolved value and holds no policy of its own.
        var configuration = new Dictionary<string, string>(
            step.Configuration,
            StringComparer.Ordinal);
        WorkflowStepTypeDefinition? contract = null;
        if (_stepTypes.TryGet(step.TypeId, step.TypeVersion, out var type))
        {
            contract = type;
            foreach (var field in type.Configuration)
            {
                if (!field.Required
                    && field.Default is not null
                    && !configuration.ContainsKey(field.Name))
                {
                    configuration[field.Name] = field.Default;
                }
            }
        }

        // A step type such as evaluate has no package output port. The runtime
        // still needs a stable output name for its wire contract.
        var outputName = step.Outputs.FirstOrDefault()?.Name
            ?? contract?.Outputs.FirstOrDefault()?.Name
            ?? "result";
        JsonObject? outputSchema = null;
        var output = step.Outputs.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, outputName, StringComparison.Ordinal));
        if (output is not null
            && IsJsonTextStep(step)
            && configuration.TryGetValue("format", out var format)
            && string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            && _modelsByPath.TryGetValue(output.ModelPath, out var outputModel))
        {
            outputSchema = WorkflowJsonSchemaBuilder.Build(outputModel, _modelsByPath);
        }

        return new WorkflowStepRequest(
            runId,
            _package.Id,
            _package.Version,
            step.Id,
            step.TypeId,
            step.TypeVersion,
            configuration,
            resolved,
            outputName,
            provider,
            model,
            feedback,
            step.ServiceKind,
            step.Operation,
            connectionId,
            capabilityToken,
            attempt,
            projectId,
            outputSchema,
            traceId);
    }

    private static bool IsJsonTextStep(WorkflowStepDefinition step) =>
        string.Equals(step.TypeId, "text.generate", StringComparison.Ordinal)
        || string.Equals(step.TypeId, "plan.generate", StringComparison.Ordinal)
        || string.Equals(step.TypeId, "text.review", StringComparison.Ordinal);

    /// <summary>Reads a recorded output for a condition on a later step.</summary>
    public bool TryGetOutput(string stepId, string outputName, out JsonNode? value)
    {
        value = null;
        return _outputs.TryGetValue(stepId, out var outputs)
            && outputs.TryGetValue(outputName, out value);
    }

    /// <summary>Validates one step response and records its outputs for later steps.</summary>
    public IReadOnlyList<string> Accept(
        WorkflowStepDefinition step,
        WorkflowStepResponse response)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(response);

        var diagnostics = new List<string>();
        var stepOutputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var output in step.Outputs)
        {
            if (!response.Outputs.TryGetValue(output.Name, out var value) || value is null)
            {
                diagnostics.Add($"Step '{step.Id}' did not return output '{output.Name}'.");
                continue;
            }

            if (!_modelsByPath.TryGetValue(output.ModelPath, out var definition))
            {
                diagnostics.Add(
                    $"Step '{step.Id}' output '{output.Name}' uses missing model '{output.ModelPath}'.");
                continue;
            }

            var validationErrors = WorkflowValueValidator
                .Validate(definition, value, _modelsByPath)
                .Select(error => $"Step '{step.Id}' output '{output.Name}': {error}")
                .ToArray();
            if (validationErrors.Length > 0 && !HasModelValidationConsumer(step, output.Name))
            {
                diagnostics.AddRange(validationErrors);
            }

            stepOutputs[output.Name] = value.DeepClone();
        }

        if (diagnostics.Count == 0)
        {
            _outputs[step.Id] = stepOutputs;
        }

        return diagnostics;
    }

    /// <summary>
    /// A model-validation evaluate step reads the raw producer output so it can
    /// return retry feedback. Defer the model check to that step in that case.
    /// </summary>
    private bool HasModelValidationConsumer(WorkflowStepDefinition step, string outputName)
    {
        var connection = $"{step.Id}.{outputName}";
        return _package.Steps.Any(candidate =>
            WorkflowModelEvaluator.ConsumesConnection(candidate, connection));
    }

    private List<string> ValidateInputs()
    {
        var diagnostics = new List<string>();
        foreach (var input in _package.Inputs)
        {
            if (!_values.TryGetValue(input.Name, out var value) || value is null)
            {
                if (input.Required)
                {
                    diagnostics.Add($"Workflow input '{input.Name}' is required.");
                }

                continue;
            }

            if (!_modelsByPath.TryGetValue(input.ModelPath, out var definition))
            {
                diagnostics.Add(
                    $"Workflow input '{input.Name}' uses missing model '{input.ModelPath}'.");
                continue;
            }

            diagnostics.AddRange(WorkflowValueValidator
                .Validate(definition, value, _modelsByPath)
                .Select(error => $"Workflow input '{input.Name}': {error}"));
        }

        return diagnostics;
    }

    private List<string> ValidateDirectStepInputs()
    {
        var diagnostics = new List<string>();
        foreach (var step in _package.Steps)
        {
            if (!_stepTypes.TryGet(step.TypeId, step.TypeVersion, out var type))
            {
                continue;
            }

            foreach (var input in step.Inputs)
            {
                if (input.From is not null)
                {
                    continue;
                }

                var port = type.Inputs.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, input.Name, StringComparison.Ordinal));
                var declared = _package.Inputs.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, input.Name, StringComparison.Ordinal));
                if (!_values.TryGetValue(input.Name, out var value) || value is null)
                {
                    if (port?.Required == true && declared?.Required != true)
                    {
                        diagnostics.Add($"Step '{step.Id}' input '{input.Name}' is required.");
                    }

                    continue;
                }

                if (declared is not null || input.ModelPath is null)
                {
                    continue;
                }

                if (!_modelsByPath.TryGetValue(input.ModelPath, out var definition))
                {
                    diagnostics.Add(
                        $"Step '{step.Id}' input '{input.Name}' uses missing model '{input.ModelPath}'.");
                    continue;
                }

                diagnostics.AddRange(WorkflowValueValidator
                    .Validate(definition, value, _modelsByPath)
                    .Select(error => $"Step '{step.Id}' input '{input.Name}': {error}"));
            }
        }

        return diagnostics;
    }

    private static bool TryOrder(
        IReadOnlyList<WorkflowStepDefinition> steps,
        out List<WorkflowStepDefinition> ordered,
        out string? error)
    {
        var byId = steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        ordered = [];
        error = null;

        foreach (var step in steps)
        {
            if (!Visit(step, byId, state, ordered, ref error))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Visit(
        WorkflowStepDefinition step,
        IReadOnlyDictionary<string, WorkflowStepDefinition> byId,
        Dictionary<string, int> state,
        List<WorkflowStepDefinition> ordered,
        ref string? error)
    {
        if (state.TryGetValue(step.Id, out var status))
        {
            if (status == 1)
            {
                error = $"Steps form a dependency cycle at '{step.Id}'.";
                return false;
            }

            return true;
        }

        state[step.Id] = 1;
        foreach (var dependency in step.Dependencies())
        {
            if (!byId.TryGetValue(dependency, out var source))
            {
                error = $"Step '{step.Id}' depends on missing step '{dependency}'.";
                return false;
            }

            if (!Visit(source, byId, state, ordered, ref error))
            {
                return false;
            }
        }

        state[step.Id] = 2;
        ordered.Add(step);
        return true;
    }
}
