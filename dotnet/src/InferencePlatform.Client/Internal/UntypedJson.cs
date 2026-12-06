using System.Text.Json;
using Microsoft.Kiota.Abstractions.Serialization;

namespace InferencePlatform.Client.Internal;

/// <summary>
/// Conversions between the generated client's untyped values and
/// <see cref="JsonElement"/>.
/// </summary>
/// <remarks>
/// The service has three genuinely open JSON fields (structured output, tool
/// arguments and per-model metadata). Kiota represents their nested values as
/// <see cref="UntypedNode"/> rather than raw JSON, so they are normalised here
/// instead of being flattened into strings or dictionaries that cannot represent
/// arrays.
/// </remarks>
internal static class UntypedJson
{
    /// <summary>Serialises an untyped node back to JSON, then clones the element.</summary>
    private static JsonElement ToElement(UntypedNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        using var stream = KiotaJsonSerializer.SerializeAsStream(node, false);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    public static JsonElement? ToElement(object? value)
    {
        return value switch
        {
            null => null,
            JsonElement element => element.ValueKind == JsonValueKind.Undefined ? null : element.Clone(),
            UntypedNode node => ToElement(node),
            _ => JsonSerializer.SerializeToElement(value),
        };
    }

    public static IReadOnlyDictionary<string, JsonElement> ToDetails(
        IDictionary<string, object>? additionalData)
    {
        if (additionalData is null || additionalData.Count == 0)
        {
            return new Dictionary<string, JsonElement>();
        }

        var result = new Dictionary<string, JsonElement>(additionalData.Count, StringComparer.Ordinal);
        foreach (var (key, value) in additionalData)
        {
            var element = ToElement(value);
            if (element is not null)
            {
                result[key] = element.Value;
            }
        }

        return result;
    }

    /// <summary>Copies a JSON object's properties into a Kiota additional-data bag.</summary>
    /// <exception cref="ArgumentException">The value is not a JSON object.</exception>
    public static void FillObject(IDictionary<string, object>? additionalData, JsonElement? value, string field)
    {
        if (value is null || additionalData is null)
        {
            return;
        }

        if (value.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException(
                $"'{field}' must be a JSON object; received {value.Value.ValueKind}.", field);
        }

        foreach (var property in value.Value.EnumerateObject())
        {
            additionalData[property.Name] = property.Value.Clone();
        }
    }
}
