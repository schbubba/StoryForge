using System.Text;
using System.Text.Json;
using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Email;
using CronusFlow.Calendar;
using CronusFlow.HostedData;
using CronusFlow.HostedData.State;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>
/// Adapts the calendar OAuth state contract to the shared cross-host hosted
/// OAuth state store. The owner type is preserved in the shared nonce field.
/// </summary>
internal sealed class HostedCalendarOAuthBridge
{
    private const string Provider = "calendar-google";
    private const string OwnerPrefix = "cf-owner:";
    private readonly HostedOAuthStateStore _store;
    private readonly string _redirectUri;
    private readonly Func<DateTimeOffset> _clock;

    public HostedCalendarOAuthBridge(
        HostedOAuthStateStore store,
        string redirectUri,
        TimeProvider? time = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            throw new ArgumentException("A calendar OAuth redirect URI is required.", nameof(redirectUri));
        }

        _redirectUri = redirectUri;
        var provider = time ?? TimeProvider.System;
        _clock = () => provider.GetUtcNow();
    }

    public CalendarOAuthStateEntry Issue(
        string userId,
        string organizationId,
        CalendarConnectionOwnerType ownerType,
        string normalizedRoute,
        string redirectUri,
        DateTimeOffset now,
        TimeSpan lifetime)
    {
        var nonce = OwnerPrefix + (ownerType == CalendarConnectionOwnerType.Organization
            ? "organization"
            : "user");
        var issued = _store.IssueAsync(
                HostedSharedScope.Tenant(organizationId),
                Provider,
                userId,
                redirectUri,
                redirectUri,
                normalizedRoute,
                now == default ? _clock() : now,
                lifetime,
                nonce,
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        return new CalendarOAuthStateEntry(
            issued.State,
            issued.CodeVerifier,
            userId,
            organizationId,
            ownerType,
            normalizedRoute,
            redirectUri,
            issued.ExpiresAt);
    }

    public bool TryConsume(
        string? state,
        string userId,
        string organizationId,
        DateTimeOffset now,
        out CalendarOAuthStateEntry? entry)
    {
        entry = null;
        if (string.IsNullOrWhiteSpace(state))
        {
            return false;
        }

        try
        {
            var consumed = _store.ConsumeAsync(
                    HostedSharedScope.Tenant(organizationId),
                    state,
                    Provider,
                    userId,
                    _redirectUri,
                    _redirectUri,
                    now == default ? _clock() : now,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (!string.Equals(consumed.UserId, userId, StringComparison.Ordinal)
                || !string.Equals(consumed.OrganizationId, organizationId, StringComparison.Ordinal)
                || !consumed.Nonce.StartsWith(OwnerPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            var ownerType = consumed.Nonce[OwnerPrefix.Length..] == "organization"
                ? CalendarConnectionOwnerType.Organization
                : CalendarConnectionOwnerType.User;
            entry = new CalendarOAuthStateEntry(
                state,
                consumed.CodeVerifier,
                consumed.UserId,
                consumed.OrganizationId,
                ownerType,
                consumed.ReturnRoute,
                consumed.RedirectUri,
                consumed.ExpiresAt);
            return true;
        }
        catch (HostedDataException)
        {
            return false;
        }
    }
}

/// <summary>
/// Adapts the email OAuth state contract to the shared cross-host store.
/// Connection display metadata that is not part of the shared contract is
/// carried in the bounded internal return-route marker and stripped before the
/// callback result is returned to the caller.
/// </summary>
internal sealed class HostedEmailOAuthBridge
{
    private const string MetadataParameter = "_cf_oauth_meta";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HostedOAuthStateStore _store;

    public HostedEmailOAuthBridge(HostedOAuthStateStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public EmailOAuthStateEntry Issue(
        string provider,
        string userId,
        string organizationId,
        string redirectUri,
        string returnRoute,
        DateTimeOffset now,
        TimeSpan lifetime,
        string? connectionName,
        string? accountEmail)
    {
        var metadata = connectionName is null && accountEmail is null
            ? null
            : Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new HostedEmailOAuthMetadata(connectionName, accountEmail),
                Json)));
        var encodedRoute = metadata is null
            ? returnRoute
            : EncodeReturnRoute(returnRoute, metadata);
        var issued = _store.IssueAsync(
                HostedSharedScope.Tenant(organizationId),
                NormalizeProvider(provider),
                userId,
                redirectUri,
                redirectUri,
                encodedRoute,
                now,
                lifetime,
                nonce: null,
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        return new EmailOAuthStateEntry(
            issued.State,
            issued.CodeVerifier,
            provider,
            userId,
            organizationId,
            redirectUri,
            returnRoute,
            issued.ExpiresAt,
            connectionName,
            accountEmail);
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
        if (string.IsNullOrWhiteSpace(state)
            || string.IsNullOrWhiteSpace(redirectUri)
            || string.IsNullOrWhiteSpace(userId)
            || string.IsNullOrWhiteSpace(organizationId))
        {
            return false;
        }

        try
        {
            var consumed = _store.ConsumeAsync(
                    HostedSharedScope.Tenant(organizationId),
                    state,
                    NormalizeProvider(provider),
                    userId,
                    redirectUri,
                    redirectUri,
                    now,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (!string.Equals(consumed.UserId, userId, StringComparison.Ordinal)
                || !string.Equals(consumed.OrganizationId, organizationId, StringComparison.Ordinal))
            {
                return false;
            }

            var (route, metadata) = DecodeReturnRoute(consumed.ReturnRoute);
            entry = new EmailOAuthStateEntry(
                state,
                consumed.CodeVerifier,
                provider,
                consumed.UserId,
                consumed.OrganizationId,
                consumed.RedirectUri,
                route,
                consumed.ExpiresAt,
                metadata?.ConnectionName,
                metadata?.AccountEmail);
            return true;
        }
        catch (HostedDataException)
        {
            return false;
        }
    }

    private static string NormalizeProvider(string provider) =>
        provider.Trim().ToLowerInvariant().Replace('_', '-');

    private static string EncodeReturnRoute(string route, string metadata)
    {
        var separator = route.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var encoded = route + separator + MetadataParameter + "=" + metadata;
        if (encoded.Length > 512 || encoded.Any(char.IsControl))
        {
            throw new EmailOAuthStateException(
                "email.oauth.state_unavailable",
                "The hosted OAuth state metadata exceeds the shared state limit.");
        }

        return encoded;
    }

    private static (string Route, HostedEmailOAuthMetadata? Metadata) DecodeReturnRoute(string route)
    {
        var marker = MetadataParameter + "=";
        var markerIndex = route.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return (route, null);
        }

        var separatorIndex = markerIndex - 1;
        var originalRoute = separatorIndex >= 0
            && (route[separatorIndex] == '?' || route[separatorIndex] == '&')
            ? route[..separatorIndex]
            : route[..markerIndex];
        if (string.IsNullOrEmpty(originalRoute))
        {
            originalRoute = "/email";
        }

        var valueStart = markerIndex + marker.Length;
        var valueEnd = route.IndexOf('&', valueStart);
        var value = valueEnd < 0
            ? route[valueStart..]
            : route[valueStart..valueEnd];
        try
        {
            var bytes = FromBase64Url(value);
            var metadata = JsonSerializer.Deserialize<HostedEmailOAuthMetadata>(bytes, Json);
            return (originalRoute, metadata);
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            return (originalRoute, null);
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = (normalized.Length % 4) switch
        {
            0 => normalized,
            2 => normalized + "==",
            3 => normalized + "=",
            _ => throw new FormatException("Invalid base64url value."),
        };
        return Convert.FromBase64String(normalized);
    }

    private sealed record HostedEmailOAuthMetadata(string? ConnectionName, string? AccountEmail);
}
