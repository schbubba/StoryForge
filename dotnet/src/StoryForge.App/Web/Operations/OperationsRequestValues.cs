using System.Globalization;
using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Shared request-value parsing for operations routes. Timestamps normalize to
/// UTC, offset-less timestamps are treated as UTC, and body and query inputs
/// use one validation-message contract.
/// </summary>
internal static class OperationsRequestValues
{
    public static DateTimeOffset? OptionalBodyTimestamp(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw InvalidTimestamp(name);
        }

        return ParseTimestamp(value.GetString(), name);
    }

    public static DateTimeOffset RequiredBodyTimestamp(JsonElement body, string name) =>
        OptionalBodyTimestamp(body, name)
        ?? throw new OperationsValidationException($"{name} is required.");

    public static DateTimeOffset? OptionalQueryTimestamp(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return ParseTimestamp(value, name);
    }

    public static DateTimeOffset RequiredQueryTimestamp(string? value, string name) =>
        OptionalQueryTimestamp(value, name)
        ?? throw new OperationsValidationException($"{name} is required.");

    public static DateTimeOffset QueryTimestampOrDefault(
        string? value,
        string name,
        DateTimeOffset defaultValue) =>
        OptionalQueryTimestamp(value, name) ?? defaultValue;

    public static int? OptionalQueryInt(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!int.TryParse(
                value.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return parsed;
    }

    public static int QueryIntOrDefault(string? value, int defaultValue, string name) =>
        OptionalQueryInt(value, name) ?? defaultValue;

    public static string? OptionalString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string.");
        }

        return value.GetString();
    }

    public static int? OptionalInt(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return number;
    }

    public static JsonElement? OptionalElement(JsonElement body, string name)
    {
        return body.TryGetProperty(name, out var value)
            && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
            ? value
            : null;
    }

    /// <summary>
    /// Integration create/update routes treat a missing or non-string field as
    /// absent and let the store's input validation decide what is required.
    /// </summary>
    public static string? StringValue(JsonElement body, string name)
    {
        return body.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    public static IReadOnlyList<string>? StringListValue(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new OperationsValidationException($"{name} must be an array of strings.");
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new OperationsValidationException($"{name} must be an array of strings.");
            }

            items.Add(item.GetString()!);
        }

        return items;
    }

    /// <summary>
    /// Patch routes distinguish a missing field (null, unchanged) from an
    /// explicit null (empty string, clear the text).
    /// </summary>
    public static string? PatchText(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return string.Empty;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string or null.");
        }

        return value.GetString() ?? string.Empty;
    }

    private static DateTimeOffset ParseTimestamp(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !DateTimeOffset.TryParse(
                value.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw InvalidTimestamp(name);
        }

        return parsed.ToUniversalTime();
    }

    private static OperationsValidationException InvalidTimestamp(string name) =>
        new($"{name} must be an ISO 8601 timestamp.");
}
