using Microsoft.Extensions.Configuration;

namespace StoryForge.App.UpdateCheck;

/// <summary>
/// Opt-in update-check settings from <c>StoryForge:Update</c>. The host never
/// calls the endpoint at startup; only an operator-run update check uses it.
/// </summary>
public sealed record UpdateCheckOptions
{
    public const string SectionName = "StoryForge:Update";

    /// <summary>HTTPS URL of the signed release metadata document.</summary>
    public string? MetadataUrl { get; init; }

    /// <summary>Path to the ECDSA P-256 public key in SPKI PEM form.</summary>
    public string? PublicKeyPath { get; init; }

    /// <summary>ECDSA P-256 public key in SPKI PEM form, for configuration providers.</summary>
    public string? PublicKey { get; init; }

    /// <summary>Release channel to accept, for example <c>stable</c>.</summary>
    public string Channel { get; init; } = "stable";

    /// <summary>Upper bound for one metadata fetch, in seconds.</summary>
    public int TimeoutSeconds { get; init; } = 5;

    public static UpdateCheckOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var timeout = 5;
        var configuredTimeout = section[nameof(TimeoutSeconds)];
        if (!string.IsNullOrWhiteSpace(configuredTimeout)
            && int.TryParse(
                configuredTimeout,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            timeout = parsed;
        }

        return new UpdateCheckOptions
        {
            MetadataUrl = Blank(section[nameof(MetadataUrl)]),
            PublicKeyPath = Blank(section[nameof(PublicKeyPath)]),
            PublicKey = Blank(section[nameof(PublicKey)])
                ?? Blank(section["PublicKeyPem"]),
            Channel = Blank(section[nameof(Channel)]) ?? "stable",
            TimeoutSeconds = timeout,
        };
    }

    private static string? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
