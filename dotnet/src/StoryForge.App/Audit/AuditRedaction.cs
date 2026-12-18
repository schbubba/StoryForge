using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoryForge.App.Audit;

/// <summary>
/// Data-minimisation rules for audit metadata. A key that could hold a secret,
/// credential, prompt or content is replaced with [REDACTED]. Size, depth and
/// value limits stop an event from exhausting storage.
/// </summary>
internal static class AuditRedaction
{
    public const string Redacted = "[REDACTED]";
    private const int MaxDepth = 4;
    private const int MaxNodes = 128;
    private const int MaxArrayItems = 32;
    private const int MaxObjectKeys = 32;
    private const int MaxStringLength = 1024;
    private const int MaxSerializedBytes = 8192;

    private static readonly HashSet<string> SensitiveTokens =
        new(StringComparer.Ordinal)
        {
            "password",
            "passphrase",
            "secret",
            "token",
            "authorization",
            "cookie",
            "privatekey",
            "credential",
            "credentials",
            "prompt",
            "content",
            "body",
        };

    public static string NormalizeMetadata(JsonElement? metadata)
    {
        if (metadata is null || metadata.Value.ValueKind is JsonValueKind.Null
            or JsonValueKind.Undefined)
        {
            return "{}";
        }

        if (metadata.Value.ValueKind != JsonValueKind.Object)
        {
            throw new AuditRequestException(
                400,
                "invalid_metadata",
                "Event metadata must be a JSON object.");
        }

        var state = new State();
        var normalized = (JsonObject?)NormalizeValue(metadata.Value, null, 0, state)
            ?? new JsonObject();
        var text = normalized.ToJsonString();
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxSerializedBytes)
        {
            throw new AuditRequestException(
                400,
                "invalid_metadata",
                "Event metadata is larger than 8192 bytes.");
        }

        return text;
    }

    public static JsonElement ParseMetadata(string json)
    {
        using var document = JsonDocument.Parse(
            string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return document.RootElement.Clone();
    }

    public static bool IsSensitiveKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var character in key)
        {
            if (char.IsUpper(character) && current.Length > 0)
            {
                words.Add(current.ToString().ToLowerInvariant());
                current.Clear();
            }

            if (char.IsLetterOrDigit(character))
            {
                current.Append(char.ToLowerInvariant(character));
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        var joined = string.Join(string.Empty, words);
        return joined.Contains("apikey", StringComparison.Ordinal)
            || joined.Contains("privatekey", StringComparison.Ordinal)
            || words.Any(SensitiveTokens.Contains);
    }

    private static JsonNode? NormalizeValue(
        JsonElement value,
        string? key,
        int depth,
        State state)
    {
        if (depth > MaxDepth)
        {
            throw new AuditRequestException(
                400,
                "invalid_metadata",
                "Event metadata is nested too deeply.");
        }

        if (++state.Nodes > MaxNodes)
        {
            throw new AuditRequestException(
                400,
                "invalid_metadata",
                "Event metadata has too many values.");
        }

        if (key is not null && IsSensitiveKey(key))
        {
            return JsonValue.Create(Redacted);
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.True:
                return JsonValue.Create(true);
            case JsonValueKind.False:
                return JsonValue.Create(false);
            case JsonValueKind.Number:
                return JsonNode.Parse(value.GetRawText());
            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                if (text.Length > MaxStringLength)
                {
                    throw new AuditRequestException(
                        400,
                        "invalid_metadata",
                        "An audit metadata string is longer than 1024 characters.");
                }

                return JsonValue.Create(text);
            case JsonValueKind.Array:
                var items = value.EnumerateArray().ToList();
                if (items.Count > MaxArrayItems)
                {
                    throw new AuditRequestException(
                        400,
                        "invalid_metadata",
                        "An audit metadata array has more than 32 items.");
                }

                var array = new JsonArray();
                foreach (var item in items)
                {
                    array.Add(NormalizeValue(item, null, depth + 1, state));
                }

                return array;
            case JsonValueKind.Object:
                var properties = value.EnumerateObject().OrderBy(
                    property => property.Name,
                    StringComparer.Ordinal).ToList();
                if (properties.Count > MaxObjectKeys)
                {
                    throw new AuditRequestException(
                        400,
                        "invalid_metadata",
                        "An audit metadata object has more than 32 keys.");
                }

                var result = new JsonObject();
                foreach (var property in properties)
                {
                    result[property.Name] = NormalizeValue(
                        property.Value,
                        property.Name,
                        depth + 1,
                        state);
                }

                return result;
            default:
                throw new AuditRequestException(
                    400,
                    "invalid_metadata",
                    "Event metadata contains an unsupported value.");
        }
    }

    private sealed class State
    {
        public int Nodes { get; set; }
    }
}
