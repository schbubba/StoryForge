using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.HostedData.Secrets;

namespace CronusFlow.HostedData.Secrets;

/// <summary>
/// Secret exclusion rules for logs, exports, snapshots and deletion cleanup.
/// Secret values and secret-manager records are never exported; references are
/// treated as secret-bearing metadata and excluded from export payloads too.
/// </summary>
public static class HostedSecretExclusion
{
    private static readonly string[] SensitivePropertyFragments =
    [
        "secret",
        "password",
        "passwd",
        "token",
        "credential",
        "apikey",
        "api_key",
        "privatekey",
        "private_key",
        "authorization",
        "cookie",
        "connectionstring",
        "connection_string",
    ];

    public static bool IsExcludedFromExport(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return HostedSecretNames.IsSecretReference(trimmed)
            || trimmed.StartsWith("hosted-secret:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("secret:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith(HostedSecretNames.HostedPrefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSensitivePropertyName(string? propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return false;
        }

        var normalized = propertyName.Trim().ToLowerInvariant();
        return SensitivePropertyFragments.Any(fragment => normalized.Contains(fragment, StringComparison.Ordinal));
    }

    public static IReadOnlyDictionary<string, string> FilterForExport(
        IReadOnlyDictionary<string, string?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var filtered = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in fields)
        {
            if (IsSensitivePropertyName(pair.Key) || IsExcludedFromExport(pair.Value))
            {
                continue;
            }

            if (pair.Value is not null)
            {
                filtered[pair.Key] = pair.Value;
            }
        }

        return filtered;
    }

    /// <summary>Redacts sensitive JSON properties and secret references before logging/export.</summary>
    public static string RedactJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return json;
        }

        try
        {
            var node = JsonNode.Parse(json);
            if (node is null)
            {
                return json;
            }

            RedactNode(node);
            return node.ToJsonString();
        }
        catch (JsonException)
        {
            return IsExcludedFromExport(json) ? "[redacted]" : json;
        }
    }

    public static string RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (IsExcludedFromExport(text))
        {
            return "[redacted]";
        }

        return text;
    }

    private static void RedactNode(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToArray())
                {
                    if (IsSensitivePropertyName(property.Key))
                    {
                        obj[property.Key] = "[redacted]";
                        continue;
                    }

                    if (property.Value is JsonValue value
                        && value.TryGetValue<string>(out var text)
                        && IsExcludedFromExport(text))
                    {
                        obj[property.Key] = "[redacted]";
                        continue;
                    }

                    if (property.Value is not null)
                    {
                        RedactNode(property.Value);
                    }
                }

                break;
            case JsonArray array:
                for (var index = 0; index < array.Count; index++)
                {
                    var item = array[index];
                    if (item is JsonValue value
                        && value.TryGetValue<string>(out var text)
                        && IsExcludedFromExport(text))
                    {
                        array[index] = "[redacted]";
                    }
                    else if (item is not null)
                    {
                        RedactNode(item);
                    }
                }

                break;
        }
    }
}
