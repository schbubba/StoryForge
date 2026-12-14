using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryForge.App.Web.Settings;

/// <summary>Safe host settings. It never carries a secret or an absolute path.</summary>
public sealed record HostSettingsDto(
    string SecurityMode,
    string Host,
    int Port,
    int MaxJsonBodyBytes,
    int MaxUploadBytes,
    bool RestartRequired,
    IReadOnlyDictionary<string, bool> FeatureFlags);

/// <summary>Changes safe host settings. An unknown key is refused.</summary>
public sealed class HostSettingsUpdateRequestDto
{
    public string? SecurityMode { get; init; }

    public string? Host { get; init; }

    public int? Port { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}
