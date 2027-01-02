using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

public sealed class EmailOAuthStateException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

internal sealed record EmailOAuthStateEntry(
    string State,
    string CodeVerifier,
    string Provider,
    string UserId,
    string OrganizationId,
    string RedirectUri,
    string ReturnRoute,
    DateTimeOffset ExpiresAt,
    string? ConnectionName = null,
    string? AccountLabel = null);

/// <summary>
/// Single-use email OAuth state and PKCE verifier store bound to provider,
/// redirect URI, user and organization. The first slice is single-process only:
/// shared-state or multi-instance OAuth needs a future durable store with
/// cross-host atomic consume.
/// </summary>
internal sealed class EmailOAuthStateStore
{
    private readonly ConcurrentDictionary<string, EmailOAuthStateEntry> _entries =
        new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly HostedEmailOAuthBridge? _hosted;

    public EmailOAuthStateStore(HostedEmailOAuthBridge? hosted = null)
    {
        _hosted = hosted;
    }

    public static (string State, string CodeVerifier, string CodeChallenge) CreatePkce()
    {
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (state, verifier, challenge);
    }

    public EmailOAuthStateEntry Issue(
        EmailOptions options,
        string provider,
        string userId,
        string organizationId,
        string? redirectUri,
        string? returnRoute,
        DateTimeOffset now,
        TimeSpan? lifetime = null,
        string? connectionName = null,
        string? accountEmail = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        provider = NormalizeProvider(provider);
        if (options.ProviderConfigurationError(provider) is { } configurationError)
        {
            throw new EmailOAuthStateException("email.oauth.not_configured", configurationError);
        }

        var approvedRedirect = provider switch
        {
            EmailProviderKinds.Gmail => options.Google.RedirectUri,
            EmailProviderKinds.MicrosoftGraph => options.Microsoft.RedirectUri,
            _ => string.Empty,
        };
        var requestedRedirect = (redirectUri ?? approvedRedirect).Trim();
        if (!string.Equals(requestedRedirect, approvedRedirect, StringComparison.Ordinal))
        {
            throw new EmailOAuthStateException(
                "email.oauth.redirect_not_approved",
                "The OAuth redirect URI is not the operator-approved redirect URI.");
        }

        var normalizedRoute = NormalizeReturnRoute(returnRoute);
        if (normalizedRoute is null)
        {
            throw new EmailOAuthStateException(
                "email.oauth.return_route_not_allowed",
                "The OAuth return route is not an allowlisted internal email route.");
        }

        var expiry = now.ToUniversalTime().Add(lifetime ?? TimeSpan.FromMinutes(10));
        var normalizedName = string.IsNullOrWhiteSpace(connectionName)
            ? null
            : EmailValidation.NormalizeName(connectionName);
        var normalizedAccountEmail = string.IsNullOrWhiteSpace(accountEmail)
            ? null
            : EmailValidation.ValidateEmailAddress(accountEmail.Trim(), "accountEmail")
                .ToLowerInvariant();
        var validatedUserId = EmailValidation.RequireSafeId(userId, "userId");
        var validatedOrganizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        if (_hosted is not null)
        {
            return _hosted.Issue(
                provider,
                validatedUserId,
                validatedOrganizationId,
                requestedRedirect,
                normalizedRoute,
                now,
                lifetime ?? TimeSpan.FromMinutes(10),
                normalizedName,
                normalizedAccountEmail);
        }

        var (state, verifier, _) = CreatePkce();
        var entry = new EmailOAuthStateEntry(
            state,
            verifier,
            provider,
            validatedUserId,
            validatedOrganizationId,
            requestedRedirect,
            normalizedRoute,
            expiry,
            normalizedName,
            normalizedAccountEmail);
        _entries[state] = entry;
        Prune(now);
        return entry;
    }

    public bool TryConsume(
        string? state,
        string provider,
        string? redirectUri,
        string userId,
        string organizationId,
        DateTimeOffset now,
        out EmailOAuthStateEntry? entry)
    {
        entry = null;
        if (_hosted is not null)
        {
            return _hosted.TryConsume(
                state,
                NormalizeProviderOrEmpty(provider),
                redirectUri,
                userId,
                organizationId,
                now,
                out entry);
        }

        if (string.IsNullOrWhiteSpace(state) || _entries.IsEmpty)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_entries.TryRemove(state, out var found))
            {
                return false;
            }

            if (found.ExpiresAt < now.ToUniversalTime()
                || !string.Equals(found.Provider, NormalizeProviderOrEmpty(provider), StringComparison.Ordinal)
                || !string.Equals(found.RedirectUri, redirectUri?.Trim(), StringComparison.Ordinal)
                || !string.Equals(found.UserId, userId, StringComparison.Ordinal)
                || !string.Equals(found.OrganizationId, organizationId, StringComparison.Ordinal))
            {
                return false;
            }

            entry = found;
            return true;
        }
    }

    public static string CodeChallenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string? NormalizeReturnRoute(string? value)
    {
        var route = value?.Trim();
        if (string.IsNullOrEmpty(route))
        {
            return "/email";
        }

        if (route.Length > 512
            || route.Any(char.IsControl)
            || !route.StartsWith('/')
            || route.StartsWith("//", StringComparison.Ordinal)
            || route.StartsWith("/\\", StringComparison.Ordinal))
        {
            return null;
        }

        return route.Equals("/email", StringComparison.Ordinal)
            || route.StartsWith("/email?", StringComparison.Ordinal)
            || route.Equals("/settings", StringComparison.Ordinal)
                ? route
                : null;
    }

    public int ClearOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        var removed = 0;
        foreach (var pair in _entries)
        {
            if (string.Equals(pair.Value.OrganizationId, organizationId, StringComparison.Ordinal)
                && _entries.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return removed;
    }

    private void Prune(DateTimeOffset now)
    {
        if (_entries.Count < 256)
        {
            return;
        }

        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAt < now)
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }
    }

    private static string NormalizeProvider(string? value) =>
        NormalizeProviderOrEmpty(value) is { Length: > 0 } provider
            ? provider
            : throw new EmailOAuthStateException(
                "email.oauth.provider_invalid",
                "The OAuth provider is not supported.");

    private static string NormalizeProviderOrEmpty(string? value) =>
        (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "google" or "gmail" => EmailProviderKinds.Gmail,
            "microsoft" or "microsoft_graph" or "graph" => EmailProviderKinds.MicrosoftGraph,
            _ => string.Empty,
        };

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
