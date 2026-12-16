using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryForge.App.Web.Settings;

/// <summary>One provider as the settings page shows it. It never carries a key.</summary>
public sealed record ProviderSettingsDto(
    string ProviderId,
    bool Enabled,
    bool Verified,
    int ModelCount,
    bool ApiKeySet,
    string ApiKeySource,
    bool RestartRequired,
    string? Warning);

/// <summary>Every provider the runtime knows, enabled or not.</summary>
public sealed record ProviderSettingsListDto(
    IReadOnlyList<ProviderSettingsDto> Providers);

/// <summary>Enables a provider or moves its endpoint. An unknown field is refused.</summary>
public sealed class ProviderUpdateRequestDto
{
    public bool? Enabled { get; init; }

    public string? BaseUrl { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>
/// A connection test. An unset base URL tests the endpoint the runtime would
/// already use. An unknown field is refused.
/// </summary>
public sealed class ProviderVerificationRequestDto
{
    public string? BaseUrl { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>The non-secret state after one credential change.</summary>
public sealed record ProviderCredentialStatusDto(
    string ProviderId,
    bool ApiKeySet,
    string ApiKeySource,
    bool RestartRequired,
    string? Warning);

/// <summary>The result of one successful provider health request.</summary>
public sealed record ProviderVerificationDto(
    string ProviderId,
    string BaseUrl,
    string HealthMethod,
    string HealthPath,
    int StatusCode,
    double LatencyMs,
    DateTimeOffset VerifiedAt);

/// <summary>One model as its provider exposes it.</summary>
public sealed record ProviderModel(
    string ProviderId,
    string ModelId,
    string State,
    IReadOnlyList<string> Capabilities);

/// <summary>The models one provider exposes.</summary>
public sealed record ProviderModelList(
    string ProviderId,
    IReadOnlyList<ProviderModel> Models);

/// <summary>Every model the runtime knows.</summary>
public sealed record RuntimeModelList(IReadOnlyList<ProviderModel> Models);
