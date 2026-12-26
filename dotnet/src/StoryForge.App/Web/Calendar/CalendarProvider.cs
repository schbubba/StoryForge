using System.Text.Json;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record ProviderToken(
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<string> Scopes);

internal sealed record ProviderCalendar(
    string ExternalCalendarId,
    string? Summary);

internal sealed record ProviderEventDraft(
    string ICalUid,
    string Title,
    string? Description,
    string? Location,
    bool AllDay,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt,
    DateOnly? StartDate,
    DateOnly? EndDateExclusive,
    string TimeZone,
    string Status,
    int Sequence,
    IReadOnlyList<CalendarReminder> Reminders,
    bool Unsupported = false);

internal sealed record ProviderEvent(
    string ExternalEventId,
    string ICalUid,
    string? ETag,
    DateTimeOffset? UpdatedAt,
    ProviderEventDraft Draft,
    bool Deleted);

internal sealed record ProviderMutationResult(
    string ExternalEventId,
    string? ETag,
    DateTimeOffset? UpdatedAt);

internal sealed record ProviderEventPage(
    IReadOnlyList<ProviderEvent> Events,
    string? NextPageToken,
    string? NextSyncToken);

internal interface ICalendarProvider
{
    string Name { get; }

    Task<ProviderToken> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken);

    Task<ProviderToken> RefreshAccessTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken);

    Task<bool> RevokeTokenAsync(string token, CancellationToken cancellationToken);

    Task<ProviderCalendar> CreateSecondaryCalendarAsync(
        string accessToken,
        string calendarName,
        CancellationToken cancellationToken);

    Task<ProviderMutationResult> InsertEventAsync(
        string accessToken,
        string externalCalendarId,
        ProviderEventDraft draft,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<ProviderMutationResult> UpdateEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        ProviderEventDraft draft,
        string? etag,
        CancellationToken cancellationToken);

    Task DeleteEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        string? etag,
        CancellationToken cancellationToken);

    Task<ProviderEvent?> GetEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        CancellationToken cancellationToken);

    Task<ProviderEvent?> FindEventByICalUidAsync(
        string accessToken,
        string externalCalendarId,
        string iCalUid,
        CancellationToken cancellationToken);

    Task<ProviderEventPage> ListEventsAsync(
        string accessToken,
        string externalCalendarId,
        string? pageToken,
        string? syncToken,
        CancellationToken cancellationToken);
}

internal class ProviderAuthException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed class ProviderScopeException(string code) : ProviderAuthException(code);

internal sealed class ProviderRateLimitException(string code, TimeSpan? retryAfter = null)
    : Exception(code)
{
    public string Code { get; } = code;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}

internal sealed class ProviderTransientException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed class ProviderUnknownOutcomeException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed class ProviderFullSyncRequiredException() : Exception("fullSyncRequired");

internal sealed class ProviderValidationException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>
/// Deterministic fake Google Calendar provider for contract and fault-injection
/// tests. It keeps state in memory and never calls the network.
/// </summary>
internal sealed class FakeGoogleCalendarProvider : ICalendarProvider
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<ProviderEvent>> _calendars =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _syncTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _changes = new(StringComparer.Ordinal);
    private int _calendarCounter;
    private int _eventCounter;
    private int _syncCounter;

    public string Name => "google";

    public string? NextCode { get; set; } = "fake-code";

    public string? NextAccessToken { get; set; } = "fake-access-token";

    public string? NextRefreshToken { get; set; } = "fake-refresh-token";

    public IReadOnlyList<string> NextScopes { get; set; } = [CalendarGoogleOptions.NarrowScope];

    public bool FailTokenExchange { get; set; }

    public bool FailRefresh { get; set; }

    public bool FailRevoke { get; set; }

    public int RevokeCalls { get; private set; }

    public int InsertCalls { get; private set; }

    public int UpdateCalls { get; private set; }

    public int DeleteCalls { get; private set; }

    public int ListCalls { get; private set; }

    public int InsertUnknownAfterWrite { get; set; }

    public int InsertTransientFailures { get; set; }

    public bool RaiseRateLimit { get; set; }

    public bool RaiseAuthFailure { get; set; }

    public bool RaiseScopeFailure { get; set; }

    public bool ForceFullSyncRequired { get; set; }

    public int PageSize { get; set; } = 50;

    public string? LastIdempotencyKey { get; private set; }

    public IReadOnlyList<string> AccessTokensSeen { get; private set; } = [];

    private readonly List<string> _tokensSeen = [];

    public Task<ProviderToken> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailTokenExchange
            || string.IsNullOrWhiteSpace(code)
            || string.IsNullOrWhiteSpace(codeVerifier)
            || string.IsNullOrWhiteSpace(redirectUri))
        {
            throw new ProviderAuthException("invalid_grant");
        }

        if (NextCode is not null && !string.Equals(code, NextCode, StringComparison.Ordinal))
        {
            throw new ProviderAuthException("invalid_grant");
        }

        return Task.FromResult(new ProviderToken(
            NextAccessToken ?? "fake-access-token",
            NextRefreshToken,
            DateTimeOffset.UtcNow.AddHours(1),
            NextScopes));
    }

    public Task<ProviderToken> RefreshAccessTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailRefresh || string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new ProviderAuthException("invalid_grant");
        }

        return Task.FromResult(new ProviderToken(
            NextAccessToken ?? "fake-access-token",
            refreshToken,
            DateTimeOffset.UtcNow.AddHours(1),
            NextScopes));
    }

    public Task<bool> RevokeTokenAsync(string token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RevokeCalls++;
        if (FailRevoke)
        {
            throw new ProviderTransientException("provider_revoke_failed");
        }

        return Task.FromResult(true);
    }

    public Task<ProviderCalendar> CreateSecondaryCalendarAsync(
        string accessToken,
        string calendarName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        lock (_gate)
        {
            var id = $"google-cal-{++_calendarCounter}";
            _calendars[id] = [];
            _syncTokens[id] = "sync-0";
            _changes[id] = 0;
            return Task.FromResult(new ProviderCalendar(id, calendarName));
        }
    }

    public Task<ProviderMutationResult> InsertEventAsync(
        string accessToken,
        string externalCalendarId,
        ProviderEventDraft draft,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        ThrowFaults(applyToWrites: true, cancellationToken);
        LastIdempotencyKey = idempotencyKey;
        lock (_gate)
        {
            var events = RequireCalendar(externalCalendarId);
            var existing = events.FirstOrDefault(item =>
                !item.Deleted && string.Equals(item.ICalUid, draft.ICalUid, StringComparison.Ordinal));
            if (existing is not null)
            {
                return Task.FromResult(new ProviderMutationResult(
                    existing.ExternalEventId,
                    existing.ETag,
                    existing.UpdatedAt));
            }

            InsertCalls++;
            if (InsertTransientFailures > 0)
            {
                InsertTransientFailures--;
                throw new ProviderTransientException("provider_unavailable");
            }

            var externalId = $"gev_{++_eventCounter}";
            var mutation = new ProviderMutationResult(
                externalId,
                $"\"etag-{_eventCounter}\"",
                DateTimeOffset.UtcNow);
            var created = new ProviderEvent(
                externalId,
                draft.ICalUid,
                mutation.ETag,
                mutation.UpdatedAt,
                draft,
                Deleted: false);
            events.Add(created);
            Bump(externalCalendarId);
            if (InsertUnknownAfterWrite > 0)
            {
                InsertUnknownAfterWrite--;
                throw new ProviderUnknownOutcomeException("unknown_commit");
            }

            return Task.FromResult(mutation);
        }
    }

    public Task<ProviderMutationResult> UpdateEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        ProviderEventDraft draft,
        string? etag,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        ThrowFaults(applyToWrites: true, cancellationToken);
        lock (_gate)
        {
            var events = RequireCalendar(externalCalendarId);
            var index = events.FindIndex(item =>
                string.Equals(item.ExternalEventId, externalEventId, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new ProviderTransientException("provider_not_found");
            }

            var current = events[index];
            if (current.Deleted)
            {
                throw new ProviderTransientException("provider_not_found");
            }

            UpdateCalls++;
            var mutation = new ProviderMutationResult(
                externalEventId,
                $"\"etag-{++_eventCounter}\"",
                DateTimeOffset.UtcNow);
            events[index] = current with
            {
                ETag = mutation.ETag,
                UpdatedAt = mutation.UpdatedAt,
                Draft = draft,
            };
            Bump(externalCalendarId);
            return Task.FromResult(mutation);
        }
    }

    public Task DeleteEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        string? etag,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        ThrowFaults(applyToWrites: true, cancellationToken);
        lock (_gate)
        {
            var events = RequireCalendar(externalCalendarId);
            var index = events.FindIndex(item =>
                string.Equals(item.ExternalEventId, externalEventId, StringComparison.Ordinal));
            if (index >= 0 && !events[index].Deleted)
            {
                DeleteCalls++;
                events[index] = events[index] with
                {
                    Deleted = true,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    ETag = $"\"etag-{++_eventCounter}\"",
                };
                Bump(externalCalendarId);
            }

            return Task.CompletedTask;
        }
    }

    public Task<ProviderEvent?> GetEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        ThrowFaults(applyToWrites: false, cancellationToken);
        lock (_gate)
        {
            var events = RequireCalendar(externalCalendarId);
            return Task.FromResult(events.FirstOrDefault(item =>
                string.Equals(item.ExternalEventId, externalEventId, StringComparison.Ordinal)));
        }
    }

    public Task<ProviderEvent?> FindEventByICalUidAsync(
        string accessToken,
        string externalCalendarId,
        string iCalUid,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        ThrowFaults(applyToWrites: false, cancellationToken);
        lock (_gate)
        {
            var events = RequireCalendar(externalCalendarId);
            return Task.FromResult(events.LastOrDefault(item =>
                string.Equals(item.ICalUid, iCalUid, StringComparison.Ordinal)));
        }
    }

    public Task<ProviderEventPage> ListEventsAsync(
        string accessToken,
        string externalCalendarId,
        string? pageToken,
        string? syncToken,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordToken(accessToken);
        ThrowFaults(applyToWrites: false, cancellationToken);
        if (ForceFullSyncRequired && syncToken is not null)
        {
            throw new ProviderFullSyncRequiredException();
        }

        lock (_gate)
        {
            ListCalls++;
            var events = RequireCalendar(externalCalendarId);
            if (syncToken is not null
                && (!_syncTokens.TryGetValue(externalCalendarId, out var currentToken)
                    || !string.Equals(currentToken, syncToken, StringComparison.Ordinal)))
            {
                throw new ProviderFullSyncRequiredException();
            }

            var start = 0;
            if (!string.IsNullOrEmpty(pageToken)
                && (!int.TryParse(pageToken, out start) || start < 0))
            {
                throw new ProviderValidationException("invalid_page_token");
            }

            var page = events.Skip(start).Take(Math.Max(1, PageSize)).ToArray();
            var next = start + page.Length < events.Count
                ? (start + page.Length).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null;
            string? nextSyncToken = null;
            if (next is null)
            {
                nextSyncToken = $"sync-{++_syncCounter}-{_changes[externalCalendarId]}";
                _syncTokens[externalCalendarId] = nextSyncToken;
            }

            return Task.FromResult(new ProviderEventPage(page, next, nextSyncToken));
        }
    }

    public void SeedExternalEvent(string externalCalendarId, ProviderEvent calendarEvent)
    {
        lock (_gate)
        {
            var events = RequireCalendar(externalCalendarId);
            var index = events.FindIndex(item =>
                string.Equals(item.ExternalEventId, calendarEvent.ExternalEventId, StringComparison.Ordinal));
            if (index >= 0)
            {
                events[index] = calendarEvent;
            }
            else
            {
                events.Add(calendarEvent);
            }

            Bump(externalCalendarId);
        }
    }

    public void SeedSecondaryCalendar(string externalCalendarId)
    {
        lock (_gate)
        {
            _calendars[externalCalendarId] = [];
            _syncTokens[externalCalendarId] = "sync-0";
            _changes[externalCalendarId] = 0;
        }
    }

    public IReadOnlyList<ProviderEvent> ReadEvents(string externalCalendarId)
    {
        lock (_gate)
        {
            return RequireCalendar(externalCalendarId).ToArray();
        }
    }

    private List<ProviderEvent> RequireCalendar(string externalCalendarId)
    {
        if (!_calendars.TryGetValue(externalCalendarId, out var events))
        {
            throw new ProviderValidationException("external_calendar_missing");
        }

        return events;
    }

    private void Bump(string externalCalendarId)
    {
        _changes[externalCalendarId] = _changes.GetValueOrDefault(externalCalendarId) + 1;
    }

    private void ThrowFaults(bool applyToWrites, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (RaiseAuthFailure)
        {
            throw new ProviderAuthException("invalid_grant");
        }

        if (RaiseScopeFailure)
        {
            throw new ProviderScopeException("insufficient_scope");
        }

        if (RaiseRateLimit)
        {
            throw new ProviderRateLimitException("rate_limit_exceeded");
        }

        if (!applyToWrites && InsertTransientFailures > 0)
        {
            InsertTransientFailures--;
            throw new ProviderTransientException("provider_unavailable");
        }
    }

    private void RecordToken(string token)
    {
        if (!string.IsNullOrEmpty(token) && !_tokensSeen.Contains(token, StringComparer.Ordinal))
        {
            _tokensSeen.Add(token);
            AccessTokensSeen = _tokensSeen.ToArray();
        }
    }
}
