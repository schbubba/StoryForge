using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using StoryForge.App.Security;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarFeedPreviewEntryDto(
    string EventId,
    string Title,
    bool AllDay,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt,
    DateOnly? StartDate,
    DateOnly? EndDateExclusive,
    string TimeZone,
    string Status,
    int Sequence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Description = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Location = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<int>? Reminders = null);

internal sealed record CalendarFeedPreviewDto(
    string CalendarId,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<string> Fields,
    IReadOnlyList<CalendarFeedPreviewEntryDto> Entries,
    int ExcludedPrivateCount,
    int EntryCount,
    bool Truncated,
    IReadOnlyList<string> Warnings);

internal sealed record CalendarFeedPublication(
    byte[] Content,
    string ETag,
    DateTimeOffset LastModified,
    int EntryCount,
    bool Truncated,
    IReadOnlyList<CalendarFeedPreviewEntryDto> Entries,
    int ExcludedPrivateCount,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<string> Fields,
    string CalendarName);

internal enum CalendarFeedAccessOutcome
{
    Allowed,
    NotFound,
    PermissionLost,
}

internal sealed record CalendarFeedAccessResult(
    CalendarFeedAccessOutcome Outcome,
    CalendarFeedRecord? Feed = null,
    CalendarRecord? Calendar = null,
    string? RevocationReason = null);

/// <summary>
/// Deterministic feed rendering, capability lookup and publisher permission
/// checks. Feeds publish native events only and never include stored-private
/// events, operational data, meeting URLs, attendees or tokens.
/// </summary>
internal sealed class CalendarFeedService
{
    public const int PastWindowDays = 30;
    public const int FutureWindowDays = 366;
    public const int MaxFeedEntries = 2000;
    public const int MaxFeedBytes = 2 * 1024 * 1024;

    private readonly CalendarStore _store;
    private readonly RbacService _rbac;

    public CalendarFeedService(CalendarStore store, RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        _store = store;
        _rbac = rbac;
    }

    public CalendarFeedAccessResult ResolveToken(string? token)
    {
        if (!CalendarFeedTokens.TryParse(token, out var selector, out var secret))
        {
            return new CalendarFeedAccessResult(CalendarFeedAccessOutcome.NotFound);
        }

        CalendarFeedRecord? feed;
        try
        {
            feed = _store.GetFeedByTokenSelector(selector);
        }
        catch (CalendarValidationException)
        {
            return new CalendarFeedAccessResult(CalendarFeedAccessOutcome.NotFound);
        }

        if (feed is null
            || feed.Status != CalendarFeedStatus.Active
            || !CalendarFeedTokens.VerifyHash(secret, feed.TokenHash))
        {
            return new CalendarFeedAccessResult(CalendarFeedAccessOutcome.NotFound);
        }

        var calendar = _store.GetCalendar(feed.OrganizationId, feed.CalendarId);
        if (calendar is null)
        {
            return new CalendarFeedAccessResult(
                CalendarFeedAccessOutcome.PermissionLost,
                feed,
                null,
                "calendar_missing");
        }

        if (calendar.Status != CalendarStatus.Active)
        {
            return new CalendarFeedAccessResult(
                CalendarFeedAccessOutcome.PermissionLost,
                feed,
                calendar,
                "calendar_archived");
        }

        if (!HasPublisherAccess(feed, calendar))
        {
            return new CalendarFeedAccessResult(
                CalendarFeedAccessOutcome.PermissionLost,
                feed,
                calendar,
                "permission_lost");
        }

        return new CalendarFeedAccessResult(
            CalendarFeedAccessOutcome.Allowed,
            feed,
            calendar);
    }

    public bool HasPublisherAccess(CalendarFeedRecord feed, CalendarRecord calendar)
    {
        if (calendar.Scope != feed.Scope
            || !string.Equals(calendar.OrganizationId, feed.OrganizationId, StringComparison.Ordinal))
        {
            return false;
        }

        var publisher = new RbacPrincipal(
            RbacPrincipal.UserType,
            feed.PublisherUserId,
            OrganizationId: feed.OrganizationId);
        if (!_rbac.IsActive(publisher))
        {
            return false;
        }

        switch (feed.Scope)
        {
            case CalendarScope.Personal:
                return string.Equals(
                        calendar.OwnerUserId,
                        feed.PublisherUserId,
                        StringComparison.Ordinal)
                    && _rbac.HasOrganizationPermission(
                        publisher,
                        feed.OrganizationId,
                        RbacPermissions.CalendarWrite);
            case CalendarScope.Organization:
                return _rbac.HasOrganizationPermission(
                    publisher,
                    feed.OrganizationId,
                    RbacPermissions.CalendarManage);
            case CalendarScope.Project:
                var project = string.IsNullOrWhiteSpace(calendar.ProjectId)
                    ? null
                    : _rbac.GetProject(calendar.ProjectId);
                return project is not null
                    && string.Equals(
                        RbacService.EffectiveOrganizationId(project),
                        feed.OrganizationId,
                        StringComparison.Ordinal)
                    && _rbac.HasProjectPermission(
                        publisher,
                        project,
                        RbacPermissions.CalendarManage);
            default:
                return false;
        }
    }

    public CalendarFeedPreviewDto Preview(
        CalendarRecord calendar,
        IReadOnlyList<string> fields,
        DateTimeOffset now)
    {
        var publication = BuildPublication(null, calendar, fields, now);
        return new CalendarFeedPreviewDto(
            calendar.CalendarId,
            publication.From,
            publication.To,
            publication.Fields,
            publication.Entries,
            publication.ExcludedPrivateCount,
            publication.EntryCount,
            publication.Truncated,
            publication.Truncated
                ? ["This preview is truncated at the feed limits."]
                : []);
    }

    public CalendarFeedPublication Render(
        CalendarFeedRecord feed,
        CalendarRecord calendar,
        IReadOnlyList<string> fields,
        DateTimeOffset now) =>
        BuildPublication(feed, calendar, fields, now);

    private CalendarFeedPublication BuildPublication(
        CalendarFeedRecord? feed,
        CalendarRecord calendar,
        IReadOnlyList<string> fields,
        DateTimeOffset now)
    {
        var normalizedFields = CalendarFeedFields.Normalize(fields);
        var nowUtc = now.ToUniversalTime();
        var from = nowUtc.AddDays(-PastWindowDays);
        var to = nowUtc.AddDays(FutureWindowDays);
        var range = _store.QueryEventsForRange(
            calendar.OrganizationId,
            [calendar.CalendarId],
            from,
            to,
            includeCancelled: true,
            limit: MaxFeedEntries + 1);
        var truncated = range.Truncated;
        var excludedPrivate = 0;
        var candidates = new List<CalendarEventRecord>();
        foreach (var calendarEvent in range.Events)
        {
            var recentTombstone = calendarEvent.Status == CalendarEventStatus.Cancelled
                && calendarEvent.CancelledAt is { } cancelledAt
                && cancelledAt >= from;
            if (calendarEvent.Visibility == CalendarEventVisibility.Private)
            {
                if (calendarEvent.Status != CalendarEventStatus.Cancelled || recentTombstone)
                {
                    excludedPrivate++;
                }

                continue;
            }

            if (calendarEvent.Status == CalendarEventStatus.Cancelled && !recentTombstone)
            {
                continue;
            }

            candidates.Add(calendarEvent);
        }

        candidates.Sort((left, right) =>
        {
            var order = SortInstant(left).CompareTo(SortInstant(right));
            return order != 0
                ? order
                : string.Compare(left.EventId, right.EventId, StringComparison.Ordinal);
        });

        var options = new ICalendarRenderOptions(
            IncludeDescription: normalizedFields.Contains("description", StringComparer.Ordinal),
            IncludeLocation: normalizedFields.Contains("location", StringComparer.Ordinal),
            IncludeReminders: normalizedFields.Contains("reminders", StringComparer.Ordinal),
            IncludeMeetingUrl: false,
            UseOccurrenceUid: true);
        var components = new List<string>();
        var preview = new List<CalendarFeedPreviewEntryDto>();
        foreach (var calendarEvent in candidates)
        {
            if (components.Count >= MaxFeedEntries)
            {
                truncated = true;
                break;
            }

            var rendered = ICalendarRenderer.RenderVEvent(calendar, calendarEvent, options: options);
            components.Add(rendered);
            preview.Add(PreviewEntry(calendarEvent, normalizedFields));
            if (calendarEvent.Status != CalendarEventStatus.Cancelled)
            {
                foreach (var exception in calendarEvent.Exceptions.Where(item =>
                             item.Action == CalendarOccurrenceExceptionAction.Modified))
                {
                    if (components.Count >= MaxFeedEntries)
                    {
                        truncated = true;
                        break;
                    }

                    components.Add(ICalendarRenderer.RenderVEventOverride(
                        calendar,
                        calendarEvent,
                        exception,
                        options));
                }
            }

            if (components.Count > MaxFeedEntries)
            {
                components.RemoveRange(MaxFeedEntries, components.Count - MaxFeedEntries);
                truncated = true;
            }
        }

        var content = RenderBounded(calendar.Name, components);
        if (content.Truncated)
        {
            truncated = true;
        }

        var bytes = content.Bytes;
        var etag = "\"" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + "\"";
        var lastModified = calendar.UpdatedAt;
        if (feed is not null && feed.UpdatedAt > lastModified)
        {
            lastModified = feed.UpdatedAt;
        }

        foreach (var calendarEvent in range.Events)
        {
            var stamp = calendarEvent.CancelledAt ?? calendarEvent.UpdatedAt;
            if (stamp > lastModified)
            {
                lastModified = stamp;
            }
        }

        return new CalendarFeedPublication(
            bytes,
            etag,
            lastModified.ToUniversalTime(),
            content.EntryCount,
            truncated,
            preview,
            excludedPrivate,
            from,
            to,
            normalizedFields,
            calendar.Name);
    }

    private static (byte[] Bytes, bool Truncated, int EntryCount) RenderBounded(
        string calendarName,
        List<string> components)
    {
        string Render(int count) =>
            ICalendarRenderer.RenderVCalendar(
                components.Take(count),
                calendarName,
                includeFeedHints: true);
        var bytes = Encoding.UTF8.GetBytes(Render(components.Count));
        if (bytes.Length <= MaxFeedBytes)
        {
            return (bytes, false, components.Count);
        }

        var low = 0;
        var high = components.Count;
        while (low < high)
        {
            var mid = low + ((high - low + 1) / 2);
            var candidate = Encoding.UTF8.GetBytes(Render(mid));
            if (candidate.Length <= MaxFeedBytes)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        var kept = Math.Clamp(low, 0, components.Count);
        var finalBytes = Encoding.UTF8.GetBytes(Render(kept));
        while (kept > 0 && finalBytes.Length > MaxFeedBytes)
        {
            kept--;
            finalBytes = Encoding.UTF8.GetBytes(Render(kept));
        }

        return (finalBytes, true, kept);
    }

    private static CalendarFeedPreviewEntryDto PreviewEntry(
        CalendarEventRecord calendarEvent,
        IReadOnlyList<string> fields)
    {
        var timed = calendarEvent.Time as CalendarEventTime.Timed;
        var allDay = calendarEvent.Time as CalendarEventTime.AllDay;
        return new CalendarFeedPreviewEntryDto(
            calendarEvent.EventId,
            calendarEvent.Title,
            calendarEvent.Time.IsAllDay,
            timed?.StartAt,
            timed?.EndAt,
            allDay?.StartDate,
            allDay?.EndDateExclusive,
            calendarEvent.TimeZone,
            CalendarDtoMapper.StatusToken(calendarEvent.Status),
            calendarEvent.Sequence,
            fields.Contains("description", StringComparer.Ordinal)
                ? calendarEvent.Description
                : null,
            fields.Contains("location", StringComparer.Ordinal)
                ? calendarEvent.Location
                : null,
            fields.Contains("reminders", StringComparer.Ordinal)
                ? calendarEvent.Reminders.Select(item => item.MinutesBeforeStart).ToArray()
                : null);
    }

    private static DateTimeOffset SortInstant(CalendarEventRecord calendarEvent) =>
        calendarEvent.Time switch
        {
            CalendarEventTime.Timed timed => timed.StartAt,
            CalendarEventTime.AllDay allDay => new DateTimeOffset(
                allDay.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
            _ => DateTimeOffset.MaxValue,
        };

    public static string? FormatHttpDate(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("R", CultureInfo.InvariantCulture);
}

internal sealed class CalendarFeedRateLimiter
{
    private readonly int _perTokenLimit;
    private readonly int _perAddressLimit;
    private readonly int _maxKeys;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTimeOffset WindowStart, int Count)> _windows =
        new(StringComparer.Ordinal);

    public CalendarFeedRateLimiter(
        int perTokenLimit = 60,
        int perAddressLimit = 300,
        int maxKeys = 8192)
    {
        _perTokenLimit = Math.Max(1, perTokenLimit);
        _perAddressLimit = Math.Max(1, perAddressLimit);
        _maxKeys = Math.Max(16, maxKeys);
    }

    public bool TryConsume(string key, DateTimeOffset now, out int retryAfterSeconds)
    {
        var window = TimeSpan.FromMinutes(1);
        var nowUtc = now.ToUniversalTime();
        var limit = key.StartsWith("token:", StringComparison.Ordinal)
            ? _perTokenLimit
            : _perAddressLimit;
        lock (_gate)
        {
            Prune(nowUtc, window);
            if (!_windows.TryGetValue(key, out var entry)
                || nowUtc - entry.WindowStart >= window)
            {
                if (_windows.Count >= _maxKeys && !_windows.ContainsKey(key))
                {
                    // Fail closed under extreme key pressure instead of growing
                    // without bound.
                    retryAfterSeconds = 60;
                    return false;
                }

                _windows[key] = (nowUtc, 1);
                retryAfterSeconds = 0;
                return true;
            }

            if (entry.Count >= limit)
            {
                var remaining = window - (nowUtc - entry.WindowStart);
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
                return false;
            }

            _windows[key] = (entry.WindowStart, entry.Count + 1);
            retryAfterSeconds = 0;
            return true;
        }
    }

    private void Prune(DateTimeOffset now, TimeSpan window)
    {
        if (_windows.Count < _maxKeys / 2)
        {
            return;
        }

        foreach (var key in _windows
                     .Where(pair => now - pair.Value.WindowStart >= window)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _windows.Remove(key);
        }
    }
}
