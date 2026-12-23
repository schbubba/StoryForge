using System.Text.Json;
using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

internal static partial class WorkflowEvaluationValidator
{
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
