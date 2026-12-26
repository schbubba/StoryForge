using Microsoft.Extensions.Configuration;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Google Calendar connection settings. The feature is disabled by default and
/// requires an explicit configured OAuth client and named review owners.
/// </summary>
public sealed record CalendarGoogleOptions
{
    /// <summary>Configuration section that carries the non-secret settings.</summary>
    public const string Section = "StoryForge:GoogleCalendar";

    /// <summary>Process environment variable that carries the OAuth client secret.</summary>
    public const string ClientSecretEnvironmentVariable =
        "STORYFORGE_GOOGLE_CALENDAR_CLIENT_SECRET";

    public const string NarrowScope =
        "https://www.googleapis.com/auth/calendar.app.created";

    public const string DefaultAuthorizationEndpoint =
        "https://accounts.google.com/o/oauth2/v2/auth";

    public const string DefaultTokenEndpoint =
        "https://oauth2.googleapis.com/token";

    public const string DefaultRevokeEndpoint =
        "https://oauth2.googleapis.com/revoke";

    /// <summary>Enables OAuth connection routes. Default is off.</summary>
    public bool Enabled { get; init; }

    /// <summary>Use the deterministic in-process fake provider for tests and local verification.</summary>
    public bool UseFakeProvider { get; init; }

    public string ClientId { get; init; } = string.Empty;

    public string ClientSecret { get; init; } = string.Empty;

    /// <summary>Registered redirect URI; loopback HTTP is allowed only for localhost/127.0.0.1.</summary>
    public string RedirectUri { get; init; } = string.Empty;

    public string AuthorizationEndpoint { get; init; } = DefaultAuthorizationEndpoint;

    public string TokenEndpoint { get; init; } = DefaultTokenEndpoint;

    public string RevokeEndpoint { get; init; } = DefaultRevokeEndpoint;

    /// <summary>Named owner for OAuth verification.</summary>
    public string? OAuthVerificationOwner { get; init; }

    /// <summary>Named owner for legal review.</summary>
    public string? LegalOwner { get; init; }

    /// <summary>Named owner for public hosting.</summary>
    public string? PublicHostingOwner { get; init; }

    /// <summary>
    /// Explicit two-way approval gate. Default off; inbound sync and conflict
    /// resolution stay disabled until C9 is verified and two-way is approved.
    /// </summary>
    public bool TwoWayEnabled { get; init; }

    /// <summary>Provider abstraction supplied by tests; production builds the real provider.</summary>
    internal ICalendarProvider? Provider { get; init; }

    /// <summary>Vault adapter supplied by tests; production builds the runtime vault adapter.</summary>
    internal ICalendarSecretVault? Vault { get; init; }

    internal TimeSpan StateLifetime { get; init; } = TimeSpan.FromMinutes(10);

    internal TimeSpan OutboxLeaseDuration { get; init; } = TimeSpan.FromMinutes(2);

    internal int MaxOutboxAttempts { get; init; } = 5;

    internal TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(30);

    internal int CircuitBreakerFailureThreshold { get; init; } = 3;

    public IReadOnlyList<string> RequestedScopes => [NarrowScope];

    /// <summary>
    /// Reads the non-secret settings from <c>StoryForge:GoogleCalendar</c>. The
    /// client secret is never read from configuration files; only the explicit
    /// argument (the named environment variable in production) supplies it.
    /// </summary>
    public static CalendarGoogleOptions FromConfiguration(
        IConfiguration configuration,
        string? clientSecret = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        if (!string.IsNullOrWhiteSpace(section["ClientSecret"]))
        {
            throw new ArgumentException(
                "Google Calendar ClientSecret must be supplied only through "
                + $"{ClientSecretEnvironmentVariable}.");
        }

        return new CalendarGoogleOptions
        {
            Enabled = ParseBool(section["Enabled"], "StoryForge:GoogleCalendar:Enabled"),
            TwoWayEnabled = ParseBool(
                section["TwoWayEnabled"],
                "StoryForge:GoogleCalendar:TwoWayEnabled"),
            ClientId = section["ClientId"]?.Trim() ?? string.Empty,
            ClientSecret = clientSecret?.Trim() ?? string.Empty,
            RedirectUri = section["RedirectUri"]?.Trim() ?? string.Empty,
            AuthorizationEndpoint = OptionalSetting(
                section["AuthorizationEndpoint"],
                DefaultAuthorizationEndpoint),
            TokenEndpoint = OptionalSetting(
                section["TokenEndpoint"],
                DefaultTokenEndpoint),
            RevokeEndpoint = OptionalSetting(
                section["RevokeEndpoint"],
                DefaultRevokeEndpoint),
            OAuthVerificationOwner = OptionalOwner(section["OAuthVerificationOwner"]),
            LegalOwner = OptionalOwner(section["LegalOwner"]),
            PublicHostingOwner = OptionalOwner(section["PublicHostingOwner"]),
        };
    }

    /// <summary>
    /// Validates the option combination. Disabled features stay valid even when
    /// unused fields are blank; an enabled feature fails closed when a required
    /// prerequisite is missing. Error messages never include secret values.
    /// </summary>
    public CalendarGoogleOptions Validate()
    {
        if (TwoWayEnabled && !Enabled)
        {
            throw new ArgumentException(
                "Two-way Google Calendar sync requires Google Calendar to be enabled.");
        }

        if (!Enabled)
        {
            return this;
        }

        if (string.IsNullOrWhiteSpace(ClientId))
        {
            throw new ArgumentException(
                "Google Calendar is enabled but no ClientId is configured.");
        }

        if (string.IsNullOrWhiteSpace(ClientSecret))
        {
            throw new ArgumentException(
                "Google Calendar is enabled but no OAuth client secret is set. "
                + $"Set {ClientSecretEnvironmentVariable}.");
        }

        if (string.IsNullOrWhiteSpace(RedirectUri)
            || !Uri.TryCreate(RedirectUri, UriKind.Absolute, out _)
            || !IsLoopbackRedirect())
        {
            throw new ArgumentException(
                "Google Calendar RedirectUri must be an absolute URI. HTTP is "
                + "allowed only for localhost or 127.0.0.1.");
        }

        ValidateEndpoint(AuthorizationEndpoint, nameof(AuthorizationEndpoint));
        ValidateEndpoint(TokenEndpoint, nameof(TokenEndpoint));
        ValidateEndpoint(RevokeEndpoint, nameof(RevokeEndpoint));
        return this;
    }

    public bool IsLoopbackRedirect()
    {
        if (!Uri.TryCreate(RedirectUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp
            && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host == "127.0.0.1"
                || uri.Host == "::1"
                || uri.Host == "[::1]");
    }

    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(RedirectUri)
        && IsLoopbackRedirect()
        && Vault is not null;

    private static bool ParseBool(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (bool.TryParse(value.Trim(), out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"{key} must be true or false.");
    }

    private static string OptionalSetting(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string? OptionalOwner(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ValidateEndpoint(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException(
                $"Google Calendar {name} must be an absolute HTTPS URL.");
        }
    }
}
