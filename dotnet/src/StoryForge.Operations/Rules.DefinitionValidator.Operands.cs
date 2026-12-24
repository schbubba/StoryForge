using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static partial class RuleDefinitionValidator
{

    private static void ValidateOperandTypes(
        int index,
        string op,
        RulePathType left,
        RulePathType right)
    {
        if (left == RulePathType.Any || right == RulePathType.Any)
        {
            ValidateOperatorForType(index, op, left);
            return;
        }

        if (left != right)
        {
            throw Invalid(
                $"conditions[{index}]: operand types must match for operator '{op}'.");
        }

        ValidateOperatorForType(index, op, left);
    }

    private static void ValidateOperatorForType(
        int index,
        string op,
        RulePathType type)
    {
        if (op is "<" or "<=" or ">" or ">=")
        {
            if (type is RulePathType.Boolean or RulePathType.List or RulePathType.Object)
            {
                throw Invalid(
                    $"conditions[{index}]: operator '{op}' requires a number, timestamp or string.");
            }

            if (type == RulePathType.Any)
            {
                throw Invalid(
                    $"conditions[{index}]: ordered operator '{op}' requires a typed path.");
            }

            return;
        }

        if (op == "contains" && type is RulePathType.Number or RulePathType.Timestamp
            or RulePathType.Boolean or RulePathType.Object)
        {
            throw Invalid(
                $"conditions[{index}]: operator 'contains' requires a string or list path.");
        }
    }

    private static void ValidateLiteralForType(
        JsonElement value,
        RulePathType type,
        string label)
    {
        switch (type)
        {
            case RulePathType.Number:
                if (value.ValueKind != JsonValueKind.Number)
                {
                    throw Invalid($"{label} must be a number for this path.");
                }

                break;
            case RulePathType.Timestamp:
                if (value.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(
                        value.GetString(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out _))
                {
                    throw Invalid($"{label} must be an ISO 8601 timestamp for this path.");
                }

                break;
            case RulePathType.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw Invalid($"{label} must be a boolean for this path.");
                }

                break;
            case RulePathType.String:
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"{label} must be a string for this path.");
                }

                break;
        }
    }

    private static void ValidateScalar(JsonElement value, string label)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            RequireSafeLiteralString(value.GetString() ?? string.Empty, label);
            return;
        }

        if (value.ValueKind is JsonValueKind.Number
            or JsonValueKind.True
            or JsonValueKind.False)
        {
            return;
        }

        throw Invalid($"{label} and its list items must be scalar values.");
    }

    private static void RequireLiteralScalar(JsonElement value, string label)
    {
        if (!IsLiteralMapping(value))
        {
            throw Invalid($"{label} must be a literal value.");
        }

        ValidateScalar(value, label);
    }

    private static void RequireLiteralToken(JsonElement value, string label, int maxLength)
    {
        var text = LiteralString(value, label);
        if (text.Length == 0
            || text.Length > maxLength
            || !SafeIdentifier.IsMatch(text))
        {
            throw Invalid($"{label} must be a bounded safe token.");
        }

        RequireSafeLiteralString(text, label);
    }

    private static void RequireLiteralIntegerRange(
        JsonElement value,
        string label,
        int minimum,
        int maximum)
    {
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number)
            || number < minimum
            || number > maximum)
        {
            throw Invalid(
                $"{label} must be an integer between {minimum} and {maximum}.");
        }
    }

    private static void RequireLiteralId(JsonElement value, string label)
    {
        var text = LiteralString(value, label);
        if (text.Length == 0 || text.Length > 128 || !SafeIdentifier.IsMatch(text))
        {
            throw Invalid($"{label} must be a safe identifier.");
        }

        RequireSafeLiteralString(text, label);
    }

    private static void RequireLiteralTimestamp(JsonElement value, string label)
    {
        var text = LiteralString(value, label);
        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out _))
        {
            throw Invalid($"{label} must be an ISO 8601 timestamp.");
        }
    }
}
