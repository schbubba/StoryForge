using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoryForge.Core.Projects;

/// <summary>
/// Safe project preferences. Credentials and host configuration never belong
/// here; they stay host-wide.
/// </summary>
public sealed record ProjectSettings(
    int Version,
    string? DefaultProvider,
    string? DefaultModel,
    bool? RequireApproval,
    string? Reviewer,
    string? RetentionPolicy)
{
    /// <summary>The settings shape this host writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Settings with no hints.</summary>
    public static ProjectSettings Empty { get; } =
        new(CurrentVersion, null, null, null, null, null);

    /// <summary>The safe keys a project may hold.</summary>
    public static IReadOnlyList<string> Keys { get; } = new[]
    {
        "version",
        "defaultProvider",
        "defaultModel",
        "requireApproval",
        "reviewer",
        "retentionPolicy",
    };

    /// <summary>
    /// Parses and validates stored or submitted settings. An empty value means
    /// the defaults. Unknown keys, secret-like keys or values, and a future
    /// version are refused with a clear message.
    /// </summary>
    public static ProjectSettings Parse(string? json)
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
            throw new ArgumentException("Project settings must be a JSON object.");
        }

        if (root is not JsonObject settings)
        {
            throw new ArgumentException("Project settings must be a JSON object.");
        }

        foreach (var pair in settings)
        {
            RefuseKey(pair.Key);
        }

        var version = ReadVersion(settings);
        return new ProjectSettings(
            version,
            ReadText(settings, "defaultProvider"),
            ReadText(settings, "defaultModel"),
            ReadBoolean(settings, "requireApproval"),
            ReadText(settings, "reviewer"),
            ReadRetention(settings));
    }

    /// <summary>The settings as their stored JSON form.</summary>
    public string ToJson()
    {
        var settings = new JsonObject { ["version"] = Version };
        Add(settings, "defaultProvider", DefaultProvider);
        Add(settings, "defaultModel", DefaultModel);
        if (RequireApproval is { } requireApproval)
        {
            settings["requireApproval"] = requireApproval;
        }

        Add(settings, "reviewer", Reviewer);
        Add(settings, "retentionPolicy", RetentionPolicy);
        return settings.ToJsonString();
    }

    private static void RefuseKey(string key)
    {
        if (IsHostSetting(key))
        {
            throw new ArgumentException(
                $"Project setting '{key}' is not allowed. Credentials and host "
                + "configuration stay host-wide.");
        }

        if (!Keys.Contains(key, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Unknown project setting '{key}'. Allowed settings: "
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
            || name.Contains("url", StringComparison.Ordinal);
    }

    private static string? ReadText(JsonObject settings, string key)
    {
        if (!settings.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new ArgumentException($"Project setting '{key}' must be a string.");
        }

        text = text.Trim();
        if (text.Length == 0)
        {
            throw new ArgumentException($"Project setting '{key}' must not be empty.");
        }

        if (text.Length > 200)
        {
            throw new ArgumentException(
                $"Project setting '{key}' must be at most 200 characters.");
        }

        if (text.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Project setting '{key}' must not contain control characters.");
        }

        if (LooksLikeCredential(text))
        {
            throw new ArgumentException(
                $"Project setting '{key}' looks like a credential. Project "
                + "settings do not hold secrets.");
        }

        return text;
    }

    /// <summary>
    /// Refuses values that are certainly credentials. A long model or provider
    /// id such as a hosted model path is not a credential and stays valid.
    /// </summary>
    private static bool LooksLikeCredential(string value) =>
        value.StartsWith("sk-", StringComparison.Ordinal)
        || value.StartsWith("Bearer ", StringComparison.Ordinal)
        || value.StartsWith("ghp_", StringComparison.Ordinal)
        || value.StartsWith("AKIA", StringComparison.Ordinal)
        ||         value.StartsWith("xoxb-", StringComparison.Ordinal)
        || value.StartsWith("sk_live_", StringComparison.Ordinal)
        || value.StartsWith("glpat-", StringComparison.Ordinal)
        || value.StartsWith("AIza", StringComparison.Ordinal)
        || (value.StartsWith("eyJ", StringComparison.Ordinal)
            && value.Count(character => character == '.') == 2)
        || IsLongHex(value);

    private static bool IsLongHex(string value) =>
        value.Length >= 40 && value.All(Uri.IsHexDigit);

    private static int ReadVersion(JsonObject settings)
    {
        if (!settings.TryGetPropertyValue("version", out var node) || node is null)
        {
            return CurrentVersion;
        }

        if (node is not JsonValue value || !value.TryGetValue<int>(out var version))
        {
            throw new ArgumentException("Project setting 'version' must be an integer.");
        }

        if (version != CurrentVersion)
        {
            throw new ArgumentException(
                $"Project settings version {version} is not supported; this host "
                + $"reads version {CurrentVersion}.");
        }

        return version;
    }

    private static bool? ReadBoolean(JsonObject settings, string key)
    {
        if (!settings.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<bool>(out var flag))
        {
            throw new ArgumentException($"Project setting '{key}' must be true or false.");
        }

        return flag;
    }

    private static string? ReadRetention(JsonObject settings)
    {
        var policy = ReadText(settings, "retentionPolicy");
        if (policy is null)
        {
            return null;
        }

        if (policy != "archive")
        {
            throw new ArgumentException(
                "Project setting 'retentionPolicy' must be 'archive'. StoryForge "
                + "archives projects; it does not hard delete them.");
        }

        return policy;
    }

    private static void Add(JsonObject settings, string key, string? value)
    {
        if (value is not null)
        {
            settings[key] = value;
        }
    }
}

/// <summary>Thrown when a project has queued, running or waiting runs.</summary>
public sealed class ProjectArchiveBlockedException : Exception
{
    public ProjectArchiveBlockedException(string message, IReadOnlyList<string> runIds)
        : base(message)
    {
        RunIds = runIds;
    }

    /// <summary>The runs that block the archive.</summary>
    public IReadOnlyList<string> RunIds { get; }
}

/// <summary>One pending approval across a project's waiting runs.</summary>
public sealed record ProjectPendingApprovalRecord(
    string RunId,
    string StepId,
    int Attempt,
    DateTimeOffset WaitingSince);
