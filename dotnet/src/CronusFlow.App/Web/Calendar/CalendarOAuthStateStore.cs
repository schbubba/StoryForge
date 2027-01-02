using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.Calendar;

namespace CronusFlow.App.Web.Calendar;

internal sealed record CalendarOAuthStateEntry(
    string State,
    string CodeVerifier,
    string UserId,
    string OrganizationId,
    CalendarConnectionOwnerType OwnerType,
    string ReturnRoute,
    string RedirectUri,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Single-use OAuth state and PKCE verifier store. State is bound to the
/// authenticated user, organization, owner type and an allowlisted internal
/// return route. Consuming a state removes it atomically.
/// </summary>
internal sealed class CalendarOAuthStateStore
{
    private readonly ConcurrentDictionary<string, CalendarOAuthStateEntry> _entries =
        new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly HostedCalendarOAuthBridge? _hosted;

    public CalendarOAuthStateStore(HostedCalendarOAuthBridge? hosted = null)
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

    public CalendarOAuthStateEntry Issue(
        string userId,
        string organizationId,
        CalendarConnectionOwnerType ownerType,
        string? returnRoute,
        string redirectUri,
        DateTimeOffset now,
        TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        var normalizedRoute = NormalizeReturnRoute(returnRoute);
        if (_hosted is not null)
        {
            return _hosted.Issue(
                userId,
                organizationId,
                ownerType,
                normalizedRoute,
                redirectUri,
                now,
                lifetime);
        }

        var (state, verifier, _) = CreatePkce();
        var entry = new CalendarOAuthStateEntry(
            state,
            verifier,
            userId,
            organizationId,
            ownerType,
            normalizedRoute,
            redirectUri,
            now.ToUniversalTime().Add(lifetime));
        _entries[state] = entry;
        Prune(now);
        return entry;
    }

    public bool TryConsume(
        string? state,
        string userId,
        string organizationId,
        DateTimeOffset now,
        out CalendarOAuthStateEntry? entry)
    {
        entry = null;
        if (_hosted is not null)
        {
            return _hosted.TryConsume(state, userId, organizationId, now, out entry);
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

    public static string NormalizeReturnRoute(string? value)
    {
        var route = value?.Trim();
        if (string.IsNullOrEmpty(route))
        {
            return "/calendar";
        }

        if (!route.StartsWith('/')
            || route.StartsWith("//", StringComparison.Ordinal)
            || route.StartsWith("/\\", StringComparison.Ordinal)
            || route.Contains('\r', StringComparison.Ordinal)
            || route.Contains('\n', StringComparison.Ordinal)
            || route.Length > 512
            || route.Any(ch => char.IsControl(ch)))
        {
            return "/calendar";
        }

        if (!route.Equals("/calendar", StringComparison.Ordinal)
            && !route.StartsWith("/calendar?", StringComparison.Ordinal)
            && !route.StartsWith("/settings", StringComparison.Ordinal))
        {
            return "/calendar";
        }

        return route;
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

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
