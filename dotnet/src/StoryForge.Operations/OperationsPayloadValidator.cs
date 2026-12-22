using System.Globalization;
using System.Text.Json;

namespace StoryForge.Operations;

public sealed record OperationsValidatedPayload(
    string Json,
    IReadOnlyList<OperationsIndexEntry> Index);

/// <summary>
/// Validates one typed payload against closed operations field definitions and
/// extracts index rows for declared searchable fields. Error messages never
/// include supplied values.
/// </summary>
public static class OperationsPayloadValidator
{
    public const int MaxPayloadBytes = 256 * 1024;
    public const int MaxListItems = 100;

    public static OperationsValidatedPayload Validate(
        IReadOnlyList<OperationsFieldDefinition> fields,
        JsonElement? supplied,
        string label = "data")
    {
        ArgumentNullException.ThrowIfNull(fields);
        var data = supplied is null || supplied.Value.ValueKind is JsonValueKind.Undefined
            ? ParseEmptyObject()
            : supplied.Value;
        if (data.ValueKind == JsonValueKind.Null)
        {
            data = ParseEmptyObject();
        }

        if (data.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"{label} must be a JSON object.");
        }

        var declared = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        foreach (var property in data.EnumerateObject())
        {
            if (!declared.ContainsKey(property.Name))
            {
                throw Invalid($"Field '{property.Name}' is not declared by the definition.");
            }
        }

        var normalized = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        var index = new List<OperationsIndexEntry>();
        foreach (var field in fields)
        {
            if (!data.TryGetProperty(field.Name, out var value)
                || value.ValueKind == JsonValueKind.Null)
            {
                if (field.Required)
                {
                    throw Invalid($"Field '{field.Name}' is required.");
                }

                continue;
            }

            var normalizedValue = NormalizeValue(field, value);
            normalized[field.Name] = normalizedValue;
            if (field.Searchable)
            {
                index.Add(new OperationsIndexEntry(
                    field.Name,
                    IndexValue(normalizedValue)));
            }
        }

        var json = JsonSerializer.Serialize(normalized, OperationsJson.Options);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
        {
            throw Invalid($"{label} exceeds the maximum payload size.");
        }

        return new OperationsValidatedPayload(json, index);
    }

    public static IReadOnlyList<string> ChangedFieldNames(
        IReadOnlyList<OperationsFieldDefinition> fields,
        string previousJson,
        string nextJson)
    {
        ArgumentNullException.ThrowIfNull(fields);
        using var previous = JsonDocument.Parse(previousJson);
        using var next = JsonDocument.Parse(nextJson);
        var changed = new List<string>();
        foreach (var field in fields)
        {
            var hasPrevious = previous.RootElement.TryGetProperty(field.Name, out var previousValue);
            var hasNext = next.RootElement.TryGetProperty(field.Name, out var nextValue);
            if (hasPrevious != hasNext
                || (hasPrevious && !JsonElementEquals(previousValue, nextValue)))
            {
                changed.Add(field.Name);
            }
        }

        return changed;
    }

    public static bool JsonEquals(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        using var leftDocument = JsonDocument.Parse(left);
        using var rightDocument = JsonDocument.Parse(right);
        return JsonElementEquals(leftDocument.RootElement, rightDocument.RootElement);
    }

    private static object NormalizeValue(OperationsFieldDefinition field, JsonElement value)
    {
        if (field.Type == "list")
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                throw Invalid($"Field '{field.Name}' must be a list.");
            }

            var items = new List<object?>();
            var count = 0;
            foreach (var item in value.EnumerateArray())
            {
                count++;
                if (count > MaxListItems)
                {
                    throw Invalid(
                        $"Field '{field.Name}' can contain at most {MaxListItems} items.");
                }

                if (item.ValueKind == JsonValueKind.Null)
                {
                    throw Invalid($"Field '{field.Name}' items must not be null.");
                }

                var itemField = new OperationsFieldDefinition(
                    field.Name,
                    field.Items!.Type,
                    Required: true,
                    EnumValues: field.Items.EnumValues,
                    ReferenceType: field.Items.ReferenceType,
                    ReferenceTypeKey: field.Items.ReferenceTypeKey);
                items.Add(NormalizeScalar(itemField, item));
            }

            return items;
        }

        return NormalizeScalar(field, value);
    }

    private static object NormalizeScalar(OperationsFieldDefinition field, JsonElement value)
    {
        switch (field.Type)
        {
            case "text":
            case "long_text":
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"Field '{field.Name}' must be text.");
                }

                var text = value.GetString() ?? string.Empty;
                var minimum = field.MinLength ?? 0;
                var maximum = field.MaxLength ?? (field.Type == "long_text" ? 20000 : 4000);
                if (text.Length < minimum || text.Length > maximum || text.Contains('\0'))
                {
                    throw Invalid(
                        $"Field '{field.Name}' length is outside the allowed range.");
                }

                return text;
            }
            case "number":
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
                {
                    throw Invalid($"Field '{field.Name}' must be a number.");
                }

                if ((field.Min is decimal minimum && number < minimum)
                    || (field.Max is decimal maximum && number > maximum))
                {
                    throw Invalid($"Field '{field.Name}' is outside the allowed range.");
                }

                return number;
            }
            case "integer":
            {
                if (value.ValueKind != JsonValueKind.Number)
                {
                    throw Invalid($"Field '{field.Name}' must be an integer.");
                }

                if (!value.TryGetInt64(out var integer)
                    && !(value.TryGetDecimal(out var decimalValue)
                        && decimal.Truncate(decimalValue) == decimalValue
                        && decimalValue is >= long.MinValue and <= long.MaxValue))
                {
                    throw Invalid($"Field '{field.Name}' must be an integer.");
                }

                var result = value.TryGetInt64(out var exact)
                    ? exact
                    : (long)value.GetDecimal();
                if ((field.Min is decimal minimum && result < minimum)
                    || (field.Max is decimal maximum && result > maximum))
                {
                    throw Invalid($"Field '{field.Name}' is outside the allowed range.");
                }

                return result;
            }
            case "boolean":
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw Invalid($"Field '{field.Name}' must be a boolean.");
                }

                return value.GetBoolean();
            case "date":
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"Field '{field.Name}' must be a date.");
                }

                var text = value.GetString() ?? string.Empty;
                if (OperationsDefinitionValidator.ParseDateOnly(text) is null)
                {
                    throw Invalid($"Field '{field.Name}' must use yyyy-MM-dd.");
                }

                return text;
            }
            case "date_time":
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"Field '{field.Name}' must be an ISO 8601 time.");
                }

                var text = value.GetString() ?? string.Empty;
                if (text.Length > 64
                    || !DateTimeOffset.TryParse(
                        text,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var timestamp))
                {
                    throw Invalid($"Field '{field.Name}' must be an ISO 8601 time.");
                }

                return timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            }
            case "enum":
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"Field '{field.Name}' must be an enum value.");
                }

                var text = value.GetString() ?? string.Empty;
                if (field.EnumValues is null || !field.EnumValues.Contains(text, StringComparer.Ordinal))
                {
                    throw Invalid($"Field '{field.Name}' is not an allowed enum value.");
                }

                return text;
            }
            case "reference":
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"Field '{field.Name}' must be a reference id.");
                }

                var text = value.GetString() ?? string.Empty;
                if (!OperationsDefinitionValidator.IsSafeToken(text, 200))
                {
                    throw Invalid($"Field '{field.Name}' must be a safe reference id.");
                }

                return text;
            }
            default:
                throw Invalid($"Field '{field.Name}' has an unsupported type.");
        }
    }

    private static string IndexValue(object? value) =>
        value switch
        {
            null => string.Empty,
            bool boolean => boolean ? "true" : "false",
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            long integer => integer.ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

    private static bool JsonElementEquals(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        return left.GetRawText() == right.GetRawText();
    }

    private static JsonElement ParseEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static OperationsValidationException Invalid(string message) => new(message);
}
