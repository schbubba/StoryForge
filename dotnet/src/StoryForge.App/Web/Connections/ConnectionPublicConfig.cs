using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// Normalizes and validates user-supplied public configuration. Secret and
/// endpoint fields are refused before a connection row is written.
/// </summary>
internal static class ConnectionPublicConfig
{
    private static readonly Regex PublicConfigKeyPattern = new(
        "^[A-Za-z][A-Za-z0-9_-]{0,63}$",
        RegexOptions.CultureInvariant);

    public static string Normalize(
        JsonElement? config,
        string serviceKind,
        IReadOnlyList<PublicConfigFieldSpec> declaredFields)
    {
        if (config is null || config.Value.ValueKind == JsonValueKind.Null)
        {
            return "{}";
        }

        if (config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ConnectionException(400, "publicConfig must be a JSON object.");
        }

        var declared = new Dictionary<string, PublicConfigFieldSpec>(StringComparer.Ordinal);
        foreach (var field in declaredFields)
        {
            declared[field.Name] = field;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new JsonObject();
        foreach (var property in config.Value.EnumerateObject())
        {
            var key = property.Name;
            if (!keys.Add(key))
            {
                throw new ConnectionException(400, "publicConfig contains a duplicate field.");
            }

            if (!PublicConfigKeyPattern.IsMatch(key))
            {
                throw new ConnectionException(400, "publicConfig has an invalid field name.");
            }

            if (IsSensitiveKey(key) || IsEndpointKey(key))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' is not allowed; secrets and endpoints are refused.");
            }

            if (property.Value.ValueKind is not (
                    JsonValueKind.String
                    or JsonValueKind.Number
                    or JsonValueKind.True
                    or JsonValueKind.False
                    or JsonValueKind.Null))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' must be a scalar value.");
            }

            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' must be a non-null scalar value.");
            }

            if (!declared.TryGetValue(key, out var spec))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' is not allowed for service kind '{serviceKind}'.");
            }

            ValidatePublicConfigValue(key, property.Value, spec);

            if (property.Value.ValueKind == JsonValueKind.String
                && (property.Value.GetString()!.Length > 500
                    || property.Value.GetString()!.Any(char.IsControl)))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' is too long or contains control characters.");
            }

            normalized[key] = JsonNode.Parse(property.Value.GetRawText());
        }

        return normalized.ToJsonString();
    }

    private static void ValidatePublicConfigValue(
        string key,
        JsonElement value,
        PublicConfigFieldSpec spec)
    {
        if (spec.Type is not null)
        {
            var matches = spec.Type switch
            {
                "string" => value.ValueKind == JsonValueKind.String,
                "integer" => value.ValueKind == JsonValueKind.Number
                    && value.TryGetInt64(out _)
                    && !value.GetRawText().Contains('.')
                    && !value.GetRawText().Contains('e')
                    && !value.GetRawText().Contains('E'),
                "number" => value.ValueKind == JsonValueKind.Number,
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                _ => false,
            };
            if (!matches)
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' must be of type '{spec.Type}'.");
            }
        }

        if (spec.Allowed.Count > 0
            && (value.ValueKind != JsonValueKind.String
                || !spec.Allowed.Contains(value.GetString()!, StringComparer.Ordinal)))
        {
            throw new ConnectionException(
                400,
                $"publicConfig field '{key}' is not one of the allowed values.");
        }
    }

    private static bool IsSensitiveKey(string key)
    {
        var normalized = NormalizeKey(key);
        return normalized.Contains("secret", StringComparison.Ordinal)
            || normalized.Contains("token", StringComparison.Ordinal)
            || normalized.Contains("password", StringComparison.Ordinal)
            || normalized.Contains("passphrase", StringComparison.Ordinal)
            || normalized.Contains("apikey", StringComparison.Ordinal)
            || normalized.Contains("credential", StringComparison.Ordinal)
            || normalized.Contains("authorization", StringComparison.Ordinal)
            || normalized.Contains("privatekey", StringComparison.Ordinal)
            || normalized == "key";
    }

    private static bool IsEndpointKey(string key)
    {
        var normalized = NormalizeKey(key);
        return normalized.Contains("endpoint", StringComparison.Ordinal)
            || normalized is "baseurl" or "url" or "host" or "origin" or "path" or "uri";
    }

    private static string NormalizeKey(string key) =>
        key.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
}
