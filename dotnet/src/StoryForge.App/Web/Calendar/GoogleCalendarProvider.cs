using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Calendar;
using StoryForge.Core.Time;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Google Calendar REST adapter restricted to OAuth 2.0 authorization code +
/// PKCE, the <c>calendar.app.created</c> scope and StoryForge-created
/// secondary calendars. It never logs tokens, codes or event content. Live
/// verification is required in an approved environment before claiming support.
/// </summary>
internal sealed class GoogleCalendarProvider : ICalendarProvider
{
    private const string ApiBase = "https://www.googleapis.com/calendar/v3";
    private readonly HttpClient _http;
    private readonly CalendarGoogleOptions _options;

    public GoogleCalendarProvider(HttpClient http, CalendarGoogleOptions options)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        _http = http;
        _options = options;
    }

    public string Name => "google";

    public async Task<ProviderToken> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = codeVerifier,
        };
        return await TokenRequestAsync(form, cancellationToken).ConfigureAwait(false);
    }

    public Task<ProviderToken> RefreshAccessTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["grant_type"] = "refresh_token",
        };
        return TokenRequestAsync(form, cancellationToken);
    }

    public async Task<bool> RevokeTokenAsync(
        string token,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{_options.RevokeEndpoint}?token={Uri.EscapeDataString(token)}");
        try
        {
            using var response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.BadRequest;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<ProviderCalendar> CreateSecondaryCalendarAsync(
        string accessToken,
        string calendarName,
        CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["summary"] = calendarName,
            ["timeZone"] = "UTC",
        };
        using var document = await SendJsonAsync(
                HttpMethod.Post,
                "/calendars",
                accessToken,
                payload,
                cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;
        return new ProviderCalendar(
            RequireString(root, "id"),
            root.TryGetProperty("summary", out var summary) ? summary.GetString() : null);
    }

    public async Task<ProviderMutationResult> InsertEventAsync(
        string accessToken,
        string externalCalendarId,
        ProviderEventDraft draft,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var payload = BuildEventPayload(draft);
        using var document = await SendJsonAsync(
                HttpMethod.Post,
                $"/calendars/{Uri.EscapeDataString(externalCalendarId)}/events?sendUpdates=none",
                accessToken,
                payload,
                cancellationToken,
                mutating: true)
            .ConfigureAwait(false);
        return ReadMutation(document.RootElement);
    }

    public async Task<ProviderMutationResult> UpdateEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        ProviderEventDraft draft,
        string? etag,
        CancellationToken cancellationToken)
    {
        var payload = BuildEventPayload(draft);
        using var document = await SendJsonAsync(
                HttpMethod.Put,
                $"/calendars/{Uri.EscapeDataString(externalCalendarId)}/events/{Uri.EscapeDataString(externalEventId)}?sendUpdates=none",
                accessToken,
                payload,
                cancellationToken,
                mutating: true,
                ifMatch: etag)
            .ConfigureAwait(false);
        return ReadMutation(document.RootElement);
    }

    public async Task DeleteEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        string? etag,
        CancellationToken cancellationToken)
    {
        using var request = NewRequest(
            HttpMethod.Delete,
            $"/calendars/{Uri.EscapeDataString(externalCalendarId)}/events/{Uri.EscapeDataString(externalEventId)}?sendUpdates=none",
            accessToken);
        if (!string.IsNullOrWhiteSpace(etag))
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        try
        {
            using var response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode
                || response.StatusCode is HttpStatusCode.NotFound
                    or HttpStatusCode.Gone)
            {
                return;
            }

            await ThrowForResponseAsync(response, cancellationToken, mutating: true).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new ProviderUnknownOutcomeException("unknown_commit");
        }
        catch (TaskCanceledException)
        {
            throw new ProviderUnknownOutcomeException("timeout");
        }
    }

    public async Task<ProviderEvent?> GetEventAsync(
        string accessToken,
        string externalCalendarId,
        string externalEventId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = await SendJsonAsync(
                    HttpMethod.Get,
                    $"/calendars/{Uri.EscapeDataString(externalCalendarId)}/events/{Uri.EscapeDataString(externalEventId)}",
                    accessToken,
                    payload: null,
                    cancellationToken)
                .ConfigureAwait(false);
            return ReadEvent(document.RootElement);
        }
        catch (ProviderTransientException exception) when (exception.Code == "provider_not_found")
        {
            return null;
        }
    }

    public async Task<ProviderEvent?> FindEventByICalUidAsync(
        string accessToken,
        string externalCalendarId,
        string iCalUid,
        CancellationToken cancellationToken)
    {
        using var document = await SendJsonAsync(
                HttpMethod.Get,
                $"/calendars/{Uri.EscapeDataString(externalCalendarId)}/events?iCalUID={Uri.EscapeDataString(iCalUid)}&maxResults=5",
                accessToken,
                payload: null,
                cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in items.EnumerateArray())
        {
            var parsed = ReadEvent(item);
            if (string.Equals(parsed.ICalUid, iCalUid, StringComparison.Ordinal)
                && !parsed.Deleted)
            {
                return parsed;
            }
        }

        return null;
    }

    public async Task<ProviderEventPage> ListEventsAsync(
        string accessToken,
        string externalCalendarId,
        string? pageToken,
        string? syncToken,
        CancellationToken cancellationToken)
    {
        var query = new StringBuilder("/calendars/");
        query.Append(Uri.EscapeDataString(externalCalendarId));
        query.Append("/events?maxResults=250&showDeleted=true");
        if (!string.IsNullOrWhiteSpace(pageToken))
        {
            query.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
        }

        if (!string.IsNullOrWhiteSpace(syncToken))
        {
            query.Append("&syncToken=").Append(Uri.EscapeDataString(syncToken));
        }

        using var document = await SendJsonAsync(
                HttpMethod.Get,
                query.ToString(),
                accessToken,
                payload: null,
                cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;
        var events = new List<ProviderEvent>();
        if (root.TryGetProperty("items", out var items)
            && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                try
                {
                    events.Add(ReadEvent(item));
                }
                catch (ProviderValidationException)
                {
                    // Malformed provider entries are skipped by the contract
                    // tests; the worker pauses the binding on repeated errors.
                }
            }
        }

        return new ProviderEventPage(
            events,
            root.TryGetProperty("nextPageToken", out var nextPage)
                ? nextPage.GetString()
                : null,
            root.TryGetProperty("nextSyncToken", out var nextSync)
                ? nextSync.GetString()
                : null);
    }

    private static JsonObject BuildEventPayload(ProviderEventDraft draft)
    {
        var payload = new JsonObject
        {
            ["iCalUID"] = draft.ICalUid,
            ["summary"] = draft.Title,
            ["status"] = string.Equals(draft.Status, "cancelled", StringComparison.Ordinal)
                ? "cancelled"
                : "confirmed",
            ["sequence"] = draft.Sequence,
            ["transparency"] = "opaque",
        };
        if (draft.Description is not null)
        {
            payload["description"] = draft.Description;
        }

        if (draft.Location is not null)
        {
            payload["location"] = draft.Location;
        }

        if (draft.AllDay
            && draft.StartDate is { } startDate
            && draft.EndDateExclusive is { } endDate)
        {
            payload["start"] = new JsonObject
            {
                ["date"] = startDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            };
            payload["end"] = new JsonObject
            {
                ["date"] = endDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            };
        }
        else if (draft.StartAt is { } startAt && draft.EndAt is { } endAt)
        {
            payload["start"] = new JsonObject
            {
                ["dateTime"] = startAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["timeZone"] = draft.TimeZone,
            };
            payload["end"] = new JsonObject
            {
                ["dateTime"] = endAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["timeZone"] = draft.TimeZone,
            };
        }

        if (draft.Reminders.Count > 0)
        {
            var overrides = new JsonArray();
            foreach (var reminder in draft.Reminders)
            {
                overrides.Add(new JsonObject
                {
                    ["method"] = "popup",
                    ["minutes"] = reminder.MinutesBeforeStart,
                });
            }

            payload["reminders"] = new JsonObject
            {
                ["useDefault"] = false,
                ["overrides"] = overrides,
            };
        }

        return payload;
    }

    private static ProviderEvent ReadEvent(JsonElement root)
    {
        var externalId = RequireString(root, "id");
        var status = root.TryGetProperty("status", out var statusValue)
            ? statusValue.GetString() ?? "confirmed"
            : "confirmed";
        var deleted = string.Equals(status, "cancelled", StringComparison.Ordinal);
        var start = root.GetProperty("start");
        var end = root.GetProperty("end");
        var allDay = start.TryGetProperty("date", out var startDateValue);
        DateOnly? startDate = null;
        DateOnly? endDate = null;
        DateTimeOffset? startAt = null;
        DateTimeOffset? endAt = null;
        if (allDay)
        {
            startDate = DateOnly.ParseExact(
                startDateValue.GetString() ?? string.Empty,
                "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture);
            endDate = DateOnly.ParseExact(
                end.GetProperty("date").GetString() ?? string.Empty,
                "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            startAt = DateTimeOffset.Parse(
                start.GetProperty("dateTime").GetString() ?? string.Empty,
                System.Globalization.CultureInfo.InvariantCulture);
            endAt = DateTimeOffset.Parse(
                end.GetProperty("dateTime").GetString() ?? string.Empty,
                System.Globalization.CultureInfo.InvariantCulture);
        }

        var timeZone = start.TryGetProperty("timeZone", out var zoneValue)
            ? zoneValue.GetString() ?? "UTC"
            : allDay
                ? "UTC"
                : "UTC";
        if (!CalendarSyncSnapshot.IsValidTimeZone(timeZone))
        {
            throw new ProviderValidationException("invalid_timezone");
        }

        var reminders = new List<CalendarReminder>();
        if (root.TryGetProperty("reminders", out var remindersValue)
            && remindersValue.TryGetProperty("overrides", out var overrides)
            && overrides.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in overrides.EnumerateArray())
            {
                if (item.TryGetProperty("minutes", out var minutes)
                    && minutes.TryGetInt32(out var value)
                    && value >= CalendarLimits.MaxReminderMinutesBeforeStart * -1
                    && value <= CalendarLimits.MaxReminderMinutesBeforeStart)
                {
                    reminders.Add(new CalendarReminder(Math.Max(0, value)));
                }
            }
        }

        var unsupported = (root.TryGetProperty("recurrence", out var recurrence)
                && recurrence.ValueKind == JsonValueKind.Array
                && recurrence.GetArrayLength() > 0)
            || (root.TryGetProperty("recurringEventId", out var recurringEventId)
                && recurringEventId.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(recurringEventId.GetString()))
            || (root.TryGetProperty("attendees", out var attendees)
                && attendees.ValueKind == JsonValueKind.Array
                && attendees.GetArrayLength() > 0);
        var draft = new ProviderEventDraft(
            root.TryGetProperty("iCalUID", out var uid) ? uid.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("summary", out var summary) ? summary.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("description", out var description) ? description.GetString() : null,
            root.TryGetProperty("location", out var location) ? location.GetString() : null,
            allDay,
            startAt,
            endAt,
            startDate,
            endDate,
            timeZone,
            status,
            root.TryGetProperty("sequence", out var sequence) && sequence.TryGetInt32(out var seq)
                ? seq
                : 0,
            reminders,
            Unsupported: unsupported);
        return new ProviderEvent(
            externalId,
            draft.ICalUid,
            root.TryGetProperty("etag", out var etag) ? etag.GetString() : null,
            root.TryGetProperty("updated", out var updated) && DateTimeOffset.TryParse(updated.GetString(), out var stamp)
                ? stamp
                : null,
            draft,
            deleted);
    }

    private static ProviderMutationResult ReadMutation(JsonElement root)
    {
        var id = RequireString(root, "id");
        return new ProviderMutationResult(
            id,
            root.TryGetProperty("etag", out var etag) ? etag.GetString() : null,
            root.TryGetProperty("updated", out var updated)
                && DateTimeOffset.TryParse(updated.GetString(), out var stamp)
                ? stamp
                : null);
    }

    private static string RequireString(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new ProviderValidationException("provider_invalid_response");
        }

        return value.GetString()!;
    }

    private async Task<ProviderToken> TokenRequestAsync(
        Dictionary<string, string> form,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(form),
        };
        try
        {
            using var response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ProviderAuthException("invalid_grant");
            }

            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using var document = await JsonDocument
                .ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var root = document.RootElement;
            var access = RequireString(root, "access_token");
            var refresh = root.TryGetProperty("refresh_token", out var refreshValue)
                ? refreshValue.GetString()
                : null;
            var expires = root.TryGetProperty("expires_in", out var expiresValue)
                && expiresValue.TryGetInt32(out var seconds)
                ? DateTimeOffset.UtcNow.AddSeconds(seconds)
                : (DateTimeOffset?)null;
            var scopes = root.TryGetProperty("scope", out var scopeValue)
                ? (scopeValue.GetString() ?? string.Empty)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                : [];
            return new ProviderToken(access, refresh, expires, scopes);
        }
        catch (HttpRequestException)
        {
            throw new ProviderTransientException("token_endpoint_unavailable");
        }
        catch (TaskCanceledException)
        {
            throw new ProviderTransientException("token_endpoint_timeout");
        }
    }

    private async Task<JsonDocument> SendJsonAsync(
        HttpMethod method,
        string relativePath,
        string accessToken,
        JsonObject? payload,
        CancellationToken cancellationToken,
        bool mutating = false,
        string? ifMatch = null)
    {
        using var request = NewRequest(method, relativePath, accessToken);
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (payload is not null)
        {
            request.Content = new StringContent(
                payload.ToJsonString(),
                Encoding.UTF8,
                "application/json");
        }

        try
        {
            using var response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                await ThrowForResponseAsync(response, cancellationToken, mutating).ConfigureAwait(false);
            }

            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            return await JsonDocument
                .ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            if (mutating)
            {
                throw new ProviderUnknownOutcomeException("unknown_commit");
            }

            throw new ProviderTransientException("provider_unavailable");
        }
        catch (TaskCanceledException)
        {
            if (mutating)
            {
                throw new ProviderUnknownOutcomeException("timeout");
            }

            throw new ProviderTransientException("provider_timeout");
        }
    }

    private static HttpRequestMessage NewRequest(
        HttpMethod method,
        string relativePath,
        string accessToken)
    {
        var request = new HttpRequestMessage(method, ApiBase + relativePath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static async Task ThrowForResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        bool mutating = false)
    {
        if (response.StatusCode == HttpStatusCode.Gone)
        {
            throw new ProviderFullSyncRequiredException();
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new ProviderAuthException("invalid_grant");
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var body = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (body.Contains("insufficientPermissions", StringComparison.OrdinalIgnoreCase)
                || body.Contains("insufficient_scope", StringComparison.OrdinalIgnoreCase)
                || body.Contains("accessNotConfigured", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProviderScopeException("insufficient_scope");
            }

            if (body.Contains("rateLimitExceeded", StringComparison.OrdinalIgnoreCase)
                || body.Contains("userRateLimitExceeded", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProviderRateLimitException("rate_limit_exceeded");
            }

            throw new ProviderAuthException("forbidden");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter?.Delta;
            throw new ProviderRateLimitException("rate_limit_exceeded", retry);
        }

        if (response.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            throw new ProviderTransientException("precondition_failed");
        }

        if ((int)response.StatusCode >= 500)
        {
            if (mutating)
            {
                throw new ProviderUnknownOutcomeException("provider_5xx");
            }

            throw new ProviderTransientException("provider_unavailable");
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new ProviderTransientException("provider_not_found");
        }

        throw new ProviderValidationException("provider_rejected");
    }
}
