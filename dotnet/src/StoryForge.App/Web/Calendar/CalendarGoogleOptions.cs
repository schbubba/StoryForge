namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Google Calendar connection settings. The feature is disabled by default and
/// requires an explicit configured OAuth client and named review owners.
/// </summary>
public sealed record CalendarGoogleOptions
{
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
}
