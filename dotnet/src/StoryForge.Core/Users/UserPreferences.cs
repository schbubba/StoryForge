using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoryForge.Core.Users;

/// <summary>
/// Safe user preferences. Host configuration and credentials never belong
/// here; unknown and secret-like keys or values are refused.
/// </summary>
public sealed record UserPreferences(
    int Version,
    string? Locale,
    string? Timezone,
    string? Theme,
    string? DefaultProvider,
    string? DefaultModel,
    string? DefaultReviewer)
{
    /// <summary>The preferences shape this host writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Preferences with no values.</summary>
    public static UserPreferences Empty { get; } =
        new(CurrentVersion, null, null, null, null, null, null);

    /// <summary>The safe keys a user may hold.</summary>
    public static IReadOnlyList<string> Keys { get; } = new[]
    {
        "version",
        "locale",
        "timezone",
        "theme",
        "defaultProvider",
        "defaultModel",
        "defaultReviewer",
    };

    /// <summary>
    /// Parses and validates stored or submitted preferences. Unknown keys,
    /// host-setting or secret-like keys and values, and a future version are
    /// refused with a clear message.
    /// </summary>
    public static UserPreferences Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            throw new ArgumentException("Preferences must be a JSON object.");
        }

        if (root is not JsonObject preferences)
        {
            throw new ArgumentException("Preferences must be a JSON object.");
        }

        foreach (var pair in preferences)
        {
            RefuseKey(pair.Key);
        }

        var version = ReadVersion(preferences);
        return new UserPreferences(
            version,
            ReadText(preferences, "locale"),
            ReadText(preferences, "timezone"),
            ReadText(preferences, "theme"),
            ReadText(preferences, "defaultProvider"),
            ReadText(preferences, "defaultModel"),
            ReadText(preferences, "defaultReviewer"));
    }

    /// <summary>
    /// Merges a PATCH object into stored preferences. A null value clears one
    /// key. The merged result is validated before it can be stored.
    /// </summary>
    public static string Merge(string? storedJson, string patchJson)
    {
        var stored = Parse(storedJson);
        JsonNode? patchRoot;
        try
        {
            patchRoot = JsonNode.Parse(patchJson);
        }
        catch (JsonException)
        {
            throw new ArgumentException("Preferences must be a JSON object.");
        }

        if (patchRoot is not JsonObject patch)
        {
            throw new ArgumentException("Preferences must be a JSON object.");
        }

        foreach (var property in patch)
        {
            RefuseKey(property.Key);
        }

        var merged = new JsonObject { ["version"] = stored.Version };
        Add(merged, "locale", stored.Locale);
        Add(merged, "timezone", stored.Timezone);
        Add(merged, "theme", stored.Theme);
        Add(merged, "defaultProvider", stored.DefaultProvider);
        Add(merged, "defaultModel", stored.DefaultModel);
        Add(merged, "defaultReviewer", stored.DefaultReviewer);
        foreach (var property in patch)
        {
            if (property.Value is null)
            {
                merged.Remove(property.Key);
            }
            else
            {
                merged[property.Key] = property.Value.DeepClone();
            }
        }

        return Parse(merged.ToJsonString()).ToJson();
    }

    /// <summary>The preferences as their stored JSON form.</summary>
    public string ToJson()
    {
        var preferences = new JsonObject { ["version"] = Version };
        Add(preferences, "locale", Locale);
        Add(preferences, "timezone", Timezone);
        Add(preferences, "theme", Theme);
        Add(preferences, "defaultProvider", DefaultProvider);
        Add(preferences, "defaultModel", DefaultModel);
        Add(preferences, "defaultReviewer", DefaultReviewer);
        return preferences.ToJsonString();
    }

    private static void RefuseKey(string key)
    {
        if (IsHostSetting(key))
        {
            throw new ArgumentException(
                $"Preference '{key}' is not allowed. Credentials and host "
                + "configuration stay host-wide.");
        }

        if (!Keys.Contains(key, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Unknown preference '{key}'. Allowed preferences: "
                + string.Join(", ", Keys) + ".");
        }
    }

    private static bool IsHostSetting(string key)
    {
        var name = key.ToLowerInvariant();
        return name.Contains("key", StringComparison.Ordinal)
            || name.Contains("token", StringComparison.Ordinal)
            || name.Contains("secret", StringComparison.Ordinal)
            || name.Contains("password", StringComparison.Ordinal)
            || name.Contains("credential", StringComparison.Ordinal)
            || name.Contains("endpoint", StringComparison.Ordinal)
            || name.Contains("certificate", StringComparison.Ordinal)
            || name.Contains("baseurl", StringComparison.Ordinal)
            || name.Contains("base_url", StringComparison.Ordinal)
            || name.Contains("tls", StringComparison.Ordinal)
            || name.Contains("auth", StringComparison.Ordinal)
            || name.Contains("url", StringComparison.Ordinal)
            || name.Contains("host", StringComparison.Ordinal)
            || name.Contains("port", StringComparison.Ordinal)
            || name.Contains("security", StringComparison.Ordinal)
            || name.Contains("bind", StringComparison.Ordinal);
    }

    private static string? ReadText(JsonObject preferences, string key)
    {
        if (!preferences.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new ArgumentException($"Preference '{key}' must be a string.");
        }

        text = text.Trim();
        if (text.Length == 0)
        {
            throw new ArgumentException($"Preference '{key}' must not be empty.");
        }

        if (text.Length > 200)
        {
            throw new ArgumentException(
                $"Preference '{key}' must be at most 200 characters.");
        }

        if (text.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Preference '{key}' must not contain control characters.");
        }

        if (LooksLikeCredential(text))
        {
            throw new ArgumentException(
                $"Preference '{key}' looks like a credential. Preferences "
                + "do not hold secrets.");
        }

        return text;
    }

    private static bool LooksLikeCredential(string value) =>
        value.StartsWith("sk-", StringComparison.Ordinal)
        || value.StartsWith("Bearer ", StringComparison.Ordinal)
        || value.StartsWith("ghp_", StringComparison.Ordinal)
        || value.StartsWith("AKIA", StringComparison.Ordinal)
        || value.StartsWith("xoxb-", StringComparison.Ordinal)
        || value.StartsWith("sk_live_", StringComparison.Ordinal)
        || value.StartsWith("glpat-", StringComparison.Ordinal)
        || value.StartsWith("AIza", StringComparison.Ordinal)
        || (value.StartsWith("eyJ", StringComparison.Ordinal)
            && value.Count(character => character == '.') == 2)
        || IsLongHex(value);

    private static bool IsLongHex(string value) =>
        value.Length >= 40 && value.All(Uri.IsHexDigit);

    private static int ReadVersion(JsonObject preferences)
    {
        if (!preferences.TryGetPropertyValue("version", out var node) || node is null)
        {
            return CurrentVersion;
        }

        if (node is not JsonValue value || !value.TryGetValue<int>(out var version))
        {
            throw new ArgumentException("Preference 'version' must be an integer.");
        }

        if (version != CurrentVersion)
        {
            throw new ArgumentException(
                $"Preferences version {version} is not supported; this host "
                + $"reads version {CurrentVersion}.");
        }

        return version;
    }

    private static void Add(JsonObject preferences, string key, string? value)
    {
        if (value is not null)
        {
            preferences[key] = value;
        }
    }
}
