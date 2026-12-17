using System.Globalization;
using System.Text.Json;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>
/// Validates the generic evaluate step configuration: condition JSON, field
/// paths and types against the source output model, and acyclic retry routing.
/// </summary>
internal static class WorkflowEvaluationValidator
{
    private const int MaxConditions = 64;
    private const int MaxConditionIdLength = 64;
    private const int MaxExplanationLength = 500;
    private const int MaxPathLength = 256;

    private static readonly HashSet<string> AllowedKeys =
        new(StringComparer.Ordinal) { "id", "field", "operator", "value", "explanation" };

    private static readonly HashSet<string> Operators =
        new(StringComparer.Ordinal) { "==", "!=", "<", "<=", ">", ">=", "contains" };

    public static void Validate(
        WorkflowStepDefinition step,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        List<WorkflowDiagnostic> diagnostics)
    {
        var hasModel = step.Configuration.TryGetValue("model", out var rawModel)
            && !string.IsNullOrWhiteSpace(rawModel);
        var modelPath = hasModel ? rawModel!.Trim() : null;
        var hasConditions = step.Configuration.TryGetValue("conditions", out var rawConditions)
            && !string.IsNullOrWhiteSpace(rawConditions);
        var configuredMethod = step.Configuration.TryGetValue("method", out var methodValue)
            ? methodValue?.Trim() ?? string.Empty
            : string.Empty;
        var method = string.IsNullOrEmpty(configuredMethod)
            ? (hasModel && !hasConditions ? "model" : "deterministic")
            : configuredMethod;
        if (!string.Equals(method, "deterministic", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(method, "model", StringComparison.OrdinalIgnoreCase))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration 'method' must be 'deterministic' or 'model'.");
        }
        else if (hasConditions && !string.Equals(method, "deterministic", StringComparison.OrdinalIgnoreCase))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration 'method' must be 'deterministic'; this platform version supports no other evaluator.");
        }
        else if (hasModel && !hasConditions && !string.Equals(method, "model", StringComparison.OrdinalIgnoreCase))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration 'method' must be 'model' when model validation is used.");
        }

        var sourceInput = step.Inputs.FirstOrDefault(input =>
            string.Equals(input.Name, "source", StringComparison.Ordinal));
        var sourceStepId = ResolveSource(step, sourceInput, modelsByPath, stepsById, out var sourceModel, diagnostics);

        var hasRetry = step.Configuration.TryGetValue("retryStep", out var rawRetry);
        var retryStep = rawRetry?.Trim();
        if (hasRetry && string.IsNullOrEmpty(retryStep))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration 'retryStep' must not be empty.");
            retryStep = null;
        }

        var maxValid = true;
        var maxRetries = 0L;
        if (step.Configuration.TryGetValue("maxRetries", out var rawMax))
        {
            if (!WorkflowPackageRules.TryParseInteger(rawMax, out maxRetries))
            {
                maxValid = false;
            }
        }

        if (retryStep is not null)
        {
            if (maxValid && maxRetries <= 0)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    "configuration 'retryStep' needs 'maxRetries' of at least 1.");
            }

            ValidateRetryTarget(step, retryStep, sourceStepId, stepsById, diagnostics);
        }
        else if (maxValid && maxRetries > 0)
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration 'maxRetries' needs a 'retryStep'.");
        }

        if (hasModel && hasConditions)
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration must use either 'conditions' or 'model', not both.");
        }
        else if (!hasModel && !hasConditions)
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration needs 'conditions' or 'model'.");
        }

        if (hasModel)
        {
            if (step.When is not null)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    "model validation step cannot use 'when'; it must always validate its source output.");
            }

            if (!modelsByPath.TryGetValue(modelPath!, out var validationModel))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"configuration 'model' references missing model '{modelPath}'.");
            }
            else if (validationModel.Kind != WorkflowDataKind.Object)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    "configuration 'model' must name an object model.");
            }

            if (sourceModel is not null
                && !string.Equals(sourceModel.SourcePath, modelPath, StringComparison.Ordinal))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"configuration 'model' must match source model '{sourceModel.SourcePath}'.");
            }

            if (sourceInput?.From is { } connection
                && !connection.StartsWith("inputs.", StringComparison.Ordinal))
            {
                var connectionDot = connection.IndexOf('.', StringComparison.Ordinal);
                var producerStepId = connectionDot > 0
                    ? connection[..connectionDot]
                    : connection;
                foreach (var other in stepsById.Values.Where(candidate =>
                    !string.Equals(candidate.Id, step.Id, StringComparison.Ordinal)
                    && (candidate.Inputs.Any(input =>
                            string.Equals(input.From, connection, StringComparison.Ordinal))
                        || (candidate.When is not null
                            && WorkflowWhenCondition.TryParse(
                                candidate.When,
                                out var when,
                                out _)
                            && string.Equals(
                                when!.SourceStep,
                                producerStepId,
                                StringComparison.Ordinal)))
                    && !DependsOnOrIs(candidate.Id, step.Id, stepsById)))
                {
                    Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigType,
                        step,
                        $"step '{other.Id}' reads '{connection}' but does not depend on evaluate step '{step.Id}'.");
                }
            }
        }

        if (hasConditions)
        {
            ValidateConditions(step, rawConditions!, sourceModel, modelsByPath, diagnostics);
        }
    }

    private static string? ResolveSource(
        WorkflowStepDefinition step,
        WorkflowStepInput? input,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        out WorkflowModelDefinition? model,
        List<WorkflowDiagnostic> diagnostics)
    {
        model = null;
        if (input is null)
        {
            return null;
        }

        if (input.ModelPath is not null
            && modelsByPath.TryGetValue(input.ModelPath, out var declared))
        {
            model = declared;
        }

        if (string.IsNullOrWhiteSpace(input.From)
            || input.From.StartsWith("inputs.", StringComparison.Ordinal))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepInvalid,
                step,
                "input 'source' must read an output of an earlier step.");
            return null;
        }

        var dot = input.From.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == input.From.Length - 1)
        {
            return null;
        }

        var sourceStepId = input.From[..dot];
        var sourceOutput = input.From[(dot + 1)..];
        if (model is null
            && stepsById.TryGetValue(sourceStepId, out var sourceStep))
        {
            var output = sourceStep.Outputs.FirstOrDefault(item =>
                string.Equals(item.Name, sourceOutput, StringComparison.Ordinal));
            if (output is not null
                && modelsByPath.TryGetValue(output.ModelPath, out var resolved))
            {
                model = resolved;
            }
        }

        return sourceStepId;
    }

    private static void ValidateRetryTarget(
        WorkflowStepDefinition step,
        string retryStep,
        string? sourceStepId,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!stepsById.ContainsKey(retryStep))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"configuration 'retryStep' names missing step '{retryStep}'.");
            return;
        }

        if (string.Equals(retryStep, step.Id, StringComparison.Ordinal))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                "configuration 'retryStep' must not name the evaluate step itself.");
            return;
        }

        if (sourceStepId is null
            || !stepsById.ContainsKey(sourceStepId)
            || DependsOnOrIs(sourceStepId, retryStep, stepsById))
        {
            return;
        }

        Add(
            diagnostics,
            WorkflowDiagnosticCodes.StepConfigType,
            step,
            $"configuration 'retryStep' must name an upstream step that source step '{sourceStepId}' depends on.");
    }

    private static bool DependsOnOrIs(
        string sourceStepId,
        string targetStepId,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById)
    {
        if (string.Equals(sourceStepId, targetStepId, StringComparison.Ordinal))
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(sourceStepId);
        while (pending.Count > 0)
        {
            var currentId = pending.Dequeue();
            if (!stepsById.TryGetValue(currentId, out var current))
            {
                continue;
            }

            foreach (var dependency in current.Dependencies())
            {
                if (string.Equals(dependency, targetStepId, StringComparison.Ordinal))
                {
                    return true;
                }

                if (seen.Add(dependency))
                {
                    pending.Enqueue(dependency);
                }
            }
        }

        return false;
    }

    private static void ValidateConditions(
        WorkflowStepDefinition step,
        string rawConditions,
        WorkflowModelDefinition? sourceModel,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawConditions);
        }
        catch (JsonException exception)
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"configuration 'conditions' is not valid JSON: {exception.Message}");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    "configuration 'conditions' must be a JSON array.");
                return;
            }

            var count = root.GetArrayLength();
            if (count == 0)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    "configuration 'conditions' must contain at least one condition.");
                return;
            }

            if (count > MaxConditions)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"configuration 'conditions' must contain at most {MaxConditions} conditions.");
                return;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in root.EnumerateArray())
            {
                ValidateCondition(
                    step,
                    item,
                    index++,
                    ids,
                    sourceModel,
                    modelsByPath,
                    diagnostics);
            }
        }
    }

    private static void ValidateCondition(
        WorkflowStepDefinition step,
        JsonElement item,
        int index,
        HashSet<string> ids,
        WorkflowModelDefinition? sourceModel,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"condition {index} must be an object.");
            return;
        }

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
        {
            if (!AllowedKeys.Contains(property.Name))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"condition {index} sets unknown key '{property.Name}'.");
            }
            else if (!properties.TryAdd(property.Name, property.Value))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"condition {index} sets '{property.Name}' more than once.");
            }
        }

        string? id = null;
        if (!properties.TryGetValue("id", out var idElement)
            || idElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(idElement.GetString()))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"condition {index} needs a non-empty string 'id'.");
        }
        else
        {
            id = idElement.GetString()!.Trim();
            if (id.Length > MaxConditionIdLength)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"condition '{id}' id must be at most {MaxConditionIdLength} characters.");
            }
            else if (!ids.Add(id))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"condition id '{id}' is used more than once.");
            }
        }

        var label = id is null ? $"condition {index}" : $"condition '{id}'";

        var fieldPath = string.Empty;
        if (!properties.TryGetValue("field", out var fieldElement)
            || fieldElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(fieldElement.GetString()))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"{label} needs a non-empty string 'field'.");
        }
        else
        {
            fieldPath = fieldElement.GetString()!.Trim();
            if (fieldPath.Length > MaxPathLength)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"{label} field path must be at most {MaxPathLength} characters.");
            }
        }

        string? op = null;
        if (!properties.TryGetValue("operator", out var opElement)
            || opElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(opElement.GetString()))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"{label} needs a string 'operator'.");
        }
        else
        {
            op = opElement.GetString()!;
            if (!Operators.Contains(op))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"{label} operator '{op}' must be one of {string.Join(", ", Operators)}.");
                op = null;
            }
        }

        if (!properties.TryGetValue("value", out var valueElement))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"{label} needs a 'value'.");
        }
        else if (!IsScalar(valueElement))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"{label} value must be a string, number, boolean or null.");
        }

        if (properties.TryGetValue("explanation", out var explanationElement))
        {
            if (explanationElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(explanationElement.GetString()))
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"{label} explanation must be a non-empty string.");
            }
            else if (explanationElement.GetString()!.Trim().Length > MaxExplanationLength)
            {
                Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    step,
                    $"{label} explanation must be at most {MaxExplanationLength} characters.");
            }
        }

        if (fieldPath.Length == 0
            || valueElement.ValueKind == JsonValueKind.Undefined
            || !properties.ContainsKey("value")
            || op is null)
        {
            return;
        }

        if (sourceModel is null)
        {
            return;
        }

        if (!TryResolveLeaf(sourceModel, fieldPath, modelsByPath, out var leaf, out var pathError))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"{label} field path '{fieldPath}' {pathError}");
            return;
        }

        if (!IsCompatible(op, valueElement, leaf!, out var compatibilityError))
        {
            Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                step,
                $"{label} {compatibilityError}");
        }
    }

    private static bool IsScalar(JsonElement value) =>
        value.ValueKind is JsonValueKind.String
            or JsonValueKind.Number
            or JsonValueKind.True
            or JsonValueKind.False
            or JsonValueKind.Null;

    private sealed record Leaf(
        string Kind,
        WorkflowFieldType? FieldType,
        WorkflowArrayItem? Items,
        WorkflowModelDefinition? Reference);

    private static bool TryResolveLeaf(
        WorkflowModelDefinition model,
        string path,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        out Leaf? leaf,
        out string error)
    {
        leaf = null;
        error = string.Empty;
        var segments = path.Split('.');
        if (segments.Any(string.IsNullOrWhiteSpace))
        {
            error = "has an empty path segment.";
            return false;
        }

        var current = model;
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            var last = index == segments.Length - 1;
            if (current.Kind != WorkflowDataKind.Object)
            {
                error = $"goes through non-object model '{current.Id}'.";
                return false;
            }

            var field = current.Fields.FirstOrDefault(item =>
                string.Equals(item.Name, segment, StringComparison.Ordinal));
            if (field is null)
            {
                error = $"names field '{segment}', which model '{current.Id}' does not declare.";
                return false;
            }

            if (last)
            {
                leaf = LeafOf(field);
                return true;
            }

            if (field.Type == WorkflowFieldType.Reference)
            {
                if (field.Reference is null
                    || !modelsByPath.TryGetValue(field.Reference, out var reference))
                {
                    error = "uses a missing model reference.";
                    return false;
                }

                current = reference;
                continue;
            }

            if (field.Type == WorkflowFieldType.Array)
            {
                var next = segments[index + 1];
                if (!int.TryParse(next, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    error = $"needs an array index after '{field.Name}'.";
                    return false;
                }

                index++;
                if (index == segments.Length - 1)
                {
                    if (field.Items is null)
                    {
                        error = $"array field '{field.Name}' has no item type.";
                        return false;
                    }

                    if (field.Items.Type == WorkflowFieldType.Reference)
                    {
                        if (field.Items.Reference is null
                            || !modelsByPath.TryGetValue(field.Items.Reference, out var itemModel))
                        {
                            error = "uses a missing array item model reference.";
                            return false;
                        }

                        leaf = new Leaf("reference", field.Items.Type, field.Items, itemModel);
                        return true;
                    }

                    leaf = new Leaf("scalar", field.Items.Type, field.Items, null);
                    return true;
                }

                if (field.Items?.Type != WorkflowFieldType.Reference
                    || field.Items.Reference is null
                    || !modelsByPath.TryGetValue(field.Items.Reference, out var itemReference))
                {
                    error = $"continues through array field '{field.Name}', which is not an object array.";
                    return false;
                }

                current = itemReference;
                continue;
            }

            error = $"continues through field '{field.Name}', which is not an object.";
            return false;
        }

        error = "has no field.";
        return false;
    }

    private static Leaf LeafOf(WorkflowModelField field) => field.Type switch
    {
        WorkflowFieldType.Reference => new Leaf("reference", field.Type, null, null),
        WorkflowFieldType.Object => new Leaf("object", field.Type, null, null),
        WorkflowFieldType.Array => new Leaf("array", field.Type, field.Items, null),
        _ => new Leaf("scalar", field.Type, null, null),
    };

    private static bool IsCompatible(
        string op,
        JsonElement value,
        Leaf leaf,
        out string error)
    {
        error = string.Empty;
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (op is not ("==" or "!="))
            {
                error = "uses null, which can only use '==' or '!='.";
                return false;
            }

            return true;
        }

        switch (leaf.Kind)
        {
            case "object":
            case "reference":
                error = "compares an object field, which can only be tested for null with '==' or '!='.";
                return false;
            case "array":
                if (op != "contains")
                {
                    error = "reads an array field, which can only use 'contains' or null equality.";
                    return false;
                }

                if (leaf.Items?.Type is not (
                    WorkflowFieldType.String
                    or WorkflowFieldType.Integer
                    or WorkflowFieldType.Number
                    or WorkflowFieldType.Boolean))
                {
                    error = "uses contains on an array that does not have scalar items.";
                    return false;
                }

                return MatchesScalar(value, leaf.Items.Type, out error);
            default:
                if (leaf.FieldType == WorkflowFieldType.Boolean
                    && op is not ("==" or "!="))
                {
                    error = "compares a boolean field, which only supports '==' and '!='.";
                    return false;
                }

                if (op == "contains" && leaf.FieldType != WorkflowFieldType.String)
                {
                    error = "uses contains on a field that is not text or an array.";
                    return false;
                }

                return MatchesScalar(value, leaf.FieldType!.Value, out error);
        }
    }

    private static bool MatchesScalar(
        JsonElement value,
        WorkflowFieldType fieldType,
        out string error)
    {
        error = string.Empty;
        var matches = fieldType switch
        {
            WorkflowFieldType.String => value.ValueKind == JsonValueKind.String,
            WorkflowFieldType.Integer => value.ValueKind == JsonValueKind.Number
                && value.TryGetDecimal(out _)
                && value.GetDecimal() == decimal.Truncate(value.GetDecimal()),
            WorkflowFieldType.Number => value.ValueKind == JsonValueKind.Number,
            WorkflowFieldType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            _ => false,
        };
        if (!matches)
        {
            error = $"value does not match field type {fieldType}.";
        }

        return matches;
    }

    private static void Add(
        List<WorkflowDiagnostic> diagnostics,
        string code,
        WorkflowStepDefinition step,
        string message) =>
        WorkflowValidatorSupport.Add(
            diagnostics,
            code,
            $"Step '{step.Id}' {message}",
            WorkflowPackageConstants.ManifestFileName);
}
