using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Certificate state. It never carries key material or an absolute path.
/// </summary>
public sealed record TlsStatusDto(
    string Mode,
    bool HasCertificate,
    string? Subject,
    string? Issuer,
    DateTimeOffset? NotBefore,
    DateTimeOffset? NotAfter,
    string? Fingerprint,
    int DaysRemaining,
    bool RestartRequired);

/// <summary>
/// A matching certificate and private key in PEM form. An unknown field is
/// refused.
/// </summary>
public sealed class TlsImportRequestDto
{
    public string? CertificatePem { get; init; }

    public string? PrivateKeyPem { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}
