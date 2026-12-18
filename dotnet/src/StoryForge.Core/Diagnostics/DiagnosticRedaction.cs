using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StoryForge.Core.Diagnostics;

/// <summary>Replaces known roots and common home paths with stable placeholders.</summary>
public sealed class DiagnosticPathScrubber
{
    private readonly IReadOnlyList<(string Placeholder, string Root)> _roots;

    public static DiagnosticPathScrubber Empty { get; } = new();

    public DiagnosticPathScrubber(IReadOnlyDictionary<string, string>? roots = null)
    {
        var prepared = new List<(string Placeholder, string Root)>();
        if (roots is not null)
        {
            foreach (var (placeholder, path) in roots)
            {
                var cleaned = (path ?? string.Empty).TrimEnd('/', '\\');
                if (cleaned.Length >= 2)
                {
                    prepared.Add((placeholder, cleaned));
                }
            }
        }

        _roots = prepared
            .OrderByDescending(item => item.Root.Length)
            .ToList();
    }

    public string Scrub(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var scanned = text;
        foreach (var (placeholder, root) in _roots)
        {
            scanned = Regex.Replace(
                scanned,
                Regex.Escape(root),
                _ => placeholder,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        return DiagnosticRedaction.HomePathRegex.Replace(scanned, "<home>");
    }
}

/// <summary>Central secret and path redaction shared by C# diagnostics.</summary>
public static class DiagnosticRedaction
{
    private const string Redacted = "***";

    private static readonly Regex SetupTokenRegex = new(
        @"setup[\s_-]*token\s*[:=]\s*\S+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ProviderKeyRegex = new(
        @"(?<![A-Za-z0-9])(?:sk-[A-Za-z0-9_-]{8,}|AIza[A-Za-z0-9_-]{20,}|"
        + @"gsk_[A-Za-z0-9]{20,}|xai-[A-Za-z0-9]{20,})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex HostTokenRegex = new(
        @"sf_[A-Za-z0-9_-]{8,}",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SecretJsonFieldRegex = new(
        @"""\s*(?<name>api_key|apiKey|token|access_token|accessToken|password|"
        + @"secret|setup_token|setupToken|authorization|cookie|refresh_token|"
        + @"client_secret|x-api-key)\s*""\s*:\s*""[^""]*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AuthHeaderRegex = new(
        @"(?<prefix>\bauthorization\s*[:=]\s*)"
        + @"(?:(?<scheme>[A-Za-z]+)\s+)?"
        + @"[^\r\n,;""'}\s]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BearerRegex = new(
        @"\bBearer\s+[A-Za-z0-9._~+/=\-]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SecretAssignmentRegex = new(
        @"(?<prefix>\b(?:api[_-]?key|access[_-]?token|refresh[_-]?token|"
        + @"client[_-]?secret|password|passwd|secret|token)\s*[:=]\s*)"
        + @"[^\s,;""'&]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SensitiveQueryRegex = new(
        @"(?<prefix>[?&](?:code|token|access_token|accessToken|api_key|apiKey|"
        + @"secret|password|setup_token|setupToken)=)[^&\s""']+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CookieHeaderRegex = new(
        @"\bCookie\s*[:=]\s*[^\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CookiePairRegex = new(
        @"(?<![A-Za-z0-9_])(?<name>sf_session|sf_csrf)=[^;\s""']+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static readonly Regex HomePathRegex = new(
        @"(?:[A-Za-z]:[\\/]Users[\\/][^\\/\s""']+|/(?:Users|home)/[^/\s""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CamelSplitRegex = new(
        @"(?<=[a-z0-9])(?=[A-Z])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> SecretFieldNames = new(
        StringComparer.Ordinal)
    {
        "access_token",
        "apikey",
        "api_key",
        "authorization",
        "bearer",
        "client_secret",
        "credential",
        "credentials",
        "key",
        "password",
        "passwd",
        "provider_key",
        "refresh_token",
        "secret",
        "token",
    };

    private static readonly string[] SecretFieldSuffixes =
    {
        "_credential",
        "_credentials",
        "_key",
        "_password",
        "_secret",
        "_token",
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string ScrubPaths(string text, DiagnosticPathScrubber? paths = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (paths ?? DiagnosticPathScrubber.Empty).Scrub(text);
    }

    public static string Redact(string text, DiagnosticPathScrubber? paths = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var redacted = SetupTokenRegex.Replace(text, "setup token: ***");
        redacted = ProviderKeyRegex.Replace(redacted, Redacted);
        redacted = HostTokenRegex.Replace(redacted, "sf_***");
        redacted = SecretJsonFieldRegex.Replace(
            redacted,
            match => "\"" + match.Groups["name"].Value + "\": \"" + Redacted + "\"");
        redacted = AuthHeaderRegex.Replace(redacted, ReplaceAuthHeader);
        redacted = BearerRegex.Replace(redacted, "Bearer ***");
        redacted = SecretAssignmentRegex.Replace(
            redacted,
            match => match.Groups["prefix"].Value + Redacted);
        redacted = SensitiveQueryRegex.Replace(
            redacted,
            match => match.Groups["prefix"].Value + Redacted);
        redacted = CookieHeaderRegex.Replace(redacted, "Cookie: ***");
        redacted = CookiePairRegex.Replace(
            redacted,
            match => match.Groups["name"].Value + "=***");
        return ScrubPaths(redacted, paths);
    }

    public static bool IsSecretField(string name)
    {
        var normalised = CamelSplitRegex.Replace((name ?? string.Empty).Trim(), "_");
        normalised = normalised.ToLowerInvariant().Replace('-', '_').Replace('.', '_');
        return SecretFieldNames.Contains(normalised)
            || SecretFieldSuffixes.Any(
                suffix => normalised.EndsWith(suffix, StringComparison.Ordinal));
    }

    public static object? RedactData(object? value, DiagnosticPathScrubber? paths = null)
    {
        var scrubber = paths ?? DiagnosticPathScrubber.Empty;
        switch (value)
        {
            case null:
                return null;
            case string text:
                return Redact(text, scrubber);
            case JsonElement element:
                return RedactElement(element, scrubber);
            case JsonObject jsonObject:
                return RedactJsonObject(jsonObject, scrubber);
            case JsonNode node:
                return RedactNode(node, scrubber);
            case IDictionary<string, object?> objectDictionary:
            {
                var result = new Dictionary<string, object?>();
                foreach (var (key, item) in objectDictionary)
                {
                    result[key] = IsSecretField(key)
                        ? Redacted
                        : RedactData(item, scrubber);
                }

                return result;
            }
            case IReadOnlyDictionary<string, object?> readOnly:
            {
                var result = new Dictionary<string, object?>();
                foreach (var (key, item) in readOnly)
                {
                    result[key] = IsSecretField(key)
                        ? Redacted
                        : RedactData(item, scrubber);
                }

                return result;
            }
            case System.Collections.IDictionary nonGenericDictionary:
            {
                var result = new Dictionary<string, object?>();
                foreach (System.Collections.DictionaryEntry entry in nonGenericDictionary)
                {
                    var key = entry.Key?.ToString() ?? string.Empty;
                    result[key] = IsSecretField(key)
                        ? Redacted
                        : RedactData(entry.Value, scrubber);
                }

                return result;
            }
            case object genericDictionary
                when IsGenericStringDictionary(genericDictionary.GetType()):
                return RedactGenericDictionary(genericDictionary, scrubber);
            case System.Collections.IEnumerable sequence:
            {
                var result = new List<object?>();
                foreach (var item in sequence)
                {
                    result.Add(RedactData(item, scrubber));
                }

                return result;
            }
            default:
                return value;
        }
    }

    public static Dictionary<string, object?>? SanitizeDetails(
        IReadOnlyDictionary<string, object?>? details,
        DiagnosticPathScrubber? paths = null)
    {
        if (details is null)
        {
            return null;
        }

        var scrubber = paths ?? DiagnosticPathScrubber.Empty;
        var cleaned = new Dictionary<string, object?>();
        var order = new List<string>();
        foreach (var (key, value) in details)
        {
            if (!DiagnosticContract.SafeDetailKeys.Contains(key))
            {
                continue;
            }

            if (!TryGetDetailScalar(value, scrubber, out var safeValue))
            {
                continue;
            }

            if (cleaned.ContainsKey(key))
            {
                continue;
            }

            cleaned[key] = safeValue;
            order.Add(key);
        }

        while (order.Count > DiagnosticContract.MaxDetailKeys)
        {
            var last = order[^1];
            order.RemoveAt(order.Count - 1);
            cleaned.Remove(last);
        }

        while (cleaned.Count > 0 &&
               CompactJsonByteCount(cleaned) > DiagnosticContract.MaxDetailsJsonBytes)
        {
            var last = order[^1];
            order.RemoveAt(order.Count - 1);
            cleaned.Remove(last);
        }

        return cleaned;
    }

    private static int CompactJsonByteCount(
        Dictionary<string, object?> details)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        var first = true;
        foreach (var (key, value) in details)
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            AppendJsonString(builder, key);
            builder.Append(':');
            AppendJsonValue(builder, value);
        }

        builder.Append('}');
        return Encoding.UTF8.GetByteCount(builder.ToString());
    }

    private static void AppendJsonValue(StringBuilder builder, object? value)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                break;
            case bool flag:
                builder.Append(flag ? "true" : "false");
                break;
            case string text:
                AppendJsonString(builder, text);
                break;
            case sbyte:
            case byte:
            case short:
            case ushort:
            case int:
            case uint:
            case long:
            case ulong:
                builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
            case float single:
                builder.Append(single.ToString("R", CultureInfo.InvariantCulture));
                break;
            case double number:
                builder.Append(number.ToString("R", CultureInfo.InvariantCulture));
                break;
            case decimal decimalNumber:
                builder.Append(decimalNumber.ToString(CultureInfo.InvariantCulture));
                break;
            case JsonElement element:
                builder.Append(element.GetRawText());
                break;
            default:
                builder.Append(JsonSerializer.Serialize(value, CompactJsonOptions));
                break;
        }
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u");
                        builder.Append(
                            ((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    internal static string SliceRunes(string value, int maxChars)
    {
        if (value.Length <= maxChars)
        {
            return value;
        }

        var runes = value.EnumerateRunes().ToList();
        if (runes.Count <= maxChars)
        {
            return value;
        }

        var builder = new StringBuilder();
        for (var index = 0; index < maxChars; index++)
        {
            builder.Append(runes[index].ToString());
        }

        return builder.ToString();
    }

    internal static string Truncate(string value, int maxChars)
    {
        if (value.Length <= maxChars)
        {
            return value;
        }

        var runes = value.EnumerateRunes().ToList();
        if (runes.Count <= maxChars)
        {
            return value;
        }

        var count = maxChars <= 3 ? maxChars : maxChars - 3;
        var builder = new StringBuilder();
        for (var index = 0; index < count; index++)
        {
            builder.Append(runes[index].ToString());
        }

        if (maxChars > 3)
        {
            builder.Append("...");
        }

        return builder.ToString();
    }

    private static string ReplaceAuthHeader(Match match)
    {
        var prefix = match.Groups["prefix"].Value;
        var scheme = match.Groups["scheme"].Value;
        if (string.Equals(scheme, "bearer", StringComparison.OrdinalIgnoreCase))
        {
            return prefix + "Bearer ***";
        }

        return prefix + Redacted;
    }

    private static bool IsGenericStringDictionary(Type type)
    {
        foreach (var candidate in type.GetInterfaces().Append(type))
        {
            if (!candidate.IsGenericType)
            {
                continue;
            }

            var definition = candidate.GetGenericTypeDefinition();
            if ((definition == typeof(IDictionary<,>) ||
                 definition == typeof(IReadOnlyDictionary<,>)) &&
                candidate.GetGenericArguments()[0] == typeof(string))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, object?> RedactGenericDictionary(
        object value,
        DiagnosticPathScrubber scrubber)
    {
        var result = new Dictionary<string, object?>();
        if (value is not System.Collections.IEnumerable items)
        {
            return result;
        }

        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            var itemType = item.GetType();
            var key = itemType.GetProperty("Key")?.GetValue(item) as string;
            if (key is null)
            {
                continue;
            }

            var itemValue = itemType.GetProperty("Value")?.GetValue(item);
            result[key] = IsSecretField(key)
                ? Redacted
                : RedactData(itemValue, scrubber);
        }

        return result;
    }

    private static Dictionary<string, object?> RedactJsonObject(
        JsonObject jsonObject,
        DiagnosticPathScrubber scrubber)
    {
        var result = new Dictionary<string, object?>();
        foreach (var (key, node) in jsonObject)
        {
            result[key] = IsSecretField(key)
                ? Redacted
                : RedactNode(node, scrubber);
        }

        return result;
    }

    private static object? RedactNode(
        JsonNode? node,
        DiagnosticPathScrubber scrubber)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject jsonObject:
                return RedactJsonObject(jsonObject, scrubber);
            case JsonArray jsonArray:
            {
                var list = new List<object?>();
                foreach (var item in jsonArray)
                {
                    list.Add(RedactNode(item, scrubber));
                }

                return list;
            }
            case JsonValue jsonValue:
                if (jsonValue.TryGetValue<string>(out var text))
                {
                    return Redact(text, scrubber);
                }

                if (jsonValue.TryGetValue<bool>(out var flag))
                {
                    return flag;
                }

                if (jsonValue.TryGetValue<int>(out var integer))
                {
                    return integer;
                }

                if (jsonValue.TryGetValue<long>(out var longInteger))
                {
                    return longInteger;
                }

                if (jsonValue.TryGetValue<double>(out var number))
                {
                    return number;
                }

                if (jsonValue.TryGetValue<decimal>(out var decimalNumber))
                {
                    return decimalNumber;
                }

                return jsonValue.ToJsonString();
            default:
                return node.ToJsonString();
        }
    }

    private static object? RedactElement(
        JsonElement element,
        DiagnosticPathScrubber scrubber)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String:
                return Redact(element.GetString() ?? string.Empty, scrubber);
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer))
                {
                    return integer;
                }

                return element.GetDouble();
            case JsonValueKind.Array:
            {
                var list = new List<object?>();
                foreach (var item in element.EnumerateArray())
                {
                    list.Add(RedactElement(item, scrubber));
                }

                return list;
            }
            case JsonValueKind.Object:
            {
                var result = new Dictionary<string, object?>();
                foreach (var property in element.EnumerateObject())
                {
                    result[property.Name] = IsSecretField(property.Name)
                        ? Redacted
                        : RedactElement(property.Value, scrubber);
                }

                return result;
            }
            default:
                return null;
        }
    }

    private static bool TryGetDetailScalar(
        object? value,
        DiagnosticPathScrubber scrubber,
        out object? cleaned)
    {
        switch (value)
        {
            case null:
                cleaned = null;
                return true;
            case string text:
                cleaned = Truncate(
                    Redact(text, scrubber),
                    DiagnosticContract.MaxDetailStringLength);
                return true;
            case bool flag:
                cleaned = flag;
                return true;
            case sbyte:
            case byte:
            case short:
            case ushort:
            case int:
            case uint:
            case long:
            case ulong:
            case float:
            case double:
            case decimal:
                cleaned = value;
                return true;
            case JsonElement element:
                switch (element.ValueKind)
                {
                    case JsonValueKind.Null:
                    case JsonValueKind.Undefined:
                        cleaned = null;
                        return true;
                    case JsonValueKind.String:
                        cleaned = Truncate(
                            Redact(element.GetString() ?? string.Empty, scrubber),
                            DiagnosticContract.MaxDetailStringLength);
                        return true;
                    case JsonValueKind.True:
                        cleaned = true;
                        return true;
                    case JsonValueKind.False:
                        cleaned = false;
                        return true;
                    case JsonValueKind.Number:
                        if (element.TryGetInt64(out var integer))
                        {
                            cleaned = integer;
                            return true;
                        }

                        if (element.TryGetDouble(out var number))
                        {
                            cleaned = number;
                            return true;
                        }

                        break;
                }

                break;
        }

        cleaned = null;
        return false;
    }
}
