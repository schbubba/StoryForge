using StoryForge.App.Security;
using StoryForge.Calendar;
using StoryForge.Core.Time;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Read-only native event projection for the unified calendar query. Recurrence
/// expansion uses the shared pure expander; private shared events become Busy
/// entries without title, deep link or edit action for non-participants.
/// </summary>
internal sealed class CalendarNativeEntryProvider : ICalendarEntryProvider
{
    private readonly CalendarStore _store;
    private readonly RbacService _rbac;
    private readonly CalendarAccessPolicy _policy;

    public CalendarNativeEntryProvider(
        CalendarStore store,
        RbacService rbac,
        CalendarAccessPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(policy);
        _store = store;
        _rbac = rbac;
        _policy = policy;
    }

    public string Source => CalendarEntryTypes.NativeEvent;

    public CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        var calendars = _store.ListCalendars(context.OrganizationId, limit: 500)
            .Where(calendar => _policy.AuthorizeCalendar(
                context.Principal,
                calendar.CalendarId,
                CalendarAccessLevel.Read).IsAllowed)
            .Where(calendar => MatchesFilters(calendar, context))
            .OrderBy(calendar => calendar.CalendarId, StringComparer.Ordinal)
            .ToArray();
        if (calendars.Length == 0)
        {
            return CalendarProviderOutcome.Ok(Source, []);
        }

        var calendarById = calendars.ToDictionary(
            calendar => calendar.CalendarId,
            StringComparer.Ordinal);
        var range = _store.QueryEventsForRange(
            context.OrganizationId,
            calendars.Select(calendar => calendar.CalendarId).ToArray(),
            context.From,
            context.To,
            context.IncludeCancelled,
            CalendarEntryLimits.MaxEntriesPerSource);
        var entries = new List<CalendarEntryCandidate>();
        var expandedTruncated = false;
        foreach (var calendarEvent in range.Events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!calendarById.TryGetValue(calendarEvent.CalendarId, out var calendar))
            {
                continue;
            }

            AppendEventEntries(
                calendar,
                calendarEvent,
                context,
                entries,
                ref expandedTruncated,
                cancellationToken);
            if (expandedTruncated
                || entries.Count > CalendarEntryLimits.MaxEntriesPerSource)
            {
                break;
            }
        }

        var truncated = range.Truncated
            || expandedTruncated
            || entries.Count > CalendarEntryLimits.MaxEntriesPerSource;
        if (entries.Count > CalendarEntryLimits.MaxEntriesPerSource)
        {
            entries = entries
                .OrderBy(item => item.SortAt)
                .ThenBy(item => item.Entry.EntryId, StringComparer.Ordinal)
                .Take(CalendarEntryLimits.MaxEntriesPerSource)
                .ToList();
        }

        return CalendarProviderOutcome.Ok(Source, entries, truncated);
    }

    private static bool MatchesFilters(
        CalendarRecord calendar,
        CalendarEntriesContext context)
    {
        if (context.CalendarIds.Count > 0
            && !context.CalendarIds.Contains(calendar.CalendarId, StringComparer.Ordinal))
        {
            return false;
        }

        if (context.ProjectId is not null)
        {
            return calendar.Scope == CalendarScope.Project
                && string.Equals(
                    calendar.ProjectId,
                    context.ProjectId,
                    StringComparison.Ordinal);
        }

        return true;
    }

    private void AppendEventEntries(
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent,
        CalendarEntriesContext context,
        List<CalendarEntryCandidate> entries,
        ref bool truncated,
        CancellationToken cancellationToken)
    {
        var detailsVisible = _policy.CanViewEventDetails(
            context.Principal,
            calendar,
            calendarEvent);
        if (calendarEvent.Status == CalendarEventStatus.Cancelled
            && !context.IncludeCancelled)
        {
            return;
        }

        var occurrences = ExpandOccurrences(
            calendar,
            calendarEvent,
            context,
            ref truncated);
        var editable = detailsVisible
            && calendarEvent.Status != CalendarEventStatus.Cancelled
            && _policy.AuthorizeCalendar(
                context.Principal,
                calendar.CalendarId,
                CalendarAccessLevel.Write).IsAllowed;
        foreach (var occurrence in occurrences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count > CalendarEntryLimits.MaxEntriesPerSource)
            {
                truncated = true;
                return;
            }

            entries.Add(BuildEntry(
                calendar,
                calendarEvent,
                occurrence,
                detailsVisible,
                editable,
                context));
        }
    }

    private static IReadOnlyList<CalendarOccurrence> ExpandOccurrences(
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent,
        CalendarEntriesContext context,
        ref bool truncated)
    {
        var series = calendarEvent;
        if (calendarEvent.Status == CalendarEventStatus.Cancelled)
        {
            // A cancelled series still yields authorized tombstones in range.
            // Expand a non-cancelled copy and mark the occurrences cancelled.
            series = calendarEvent with { Status = CalendarEventStatus.Confirmed };
        }

        if (calendarEvent.Status == CalendarEventStatus.Cancelled
            && calendarEvent.Recurrence is null)
        {
            var zone = PlatformTimeZones.Find(calendarEvent.TimeZone);
            return Overlaps(calendarEvent.Time, zone, context.From, context.To)
                ? [new CalendarOccurrence(
                    calendarEvent.EventId,
                    SingleOccurrenceKey(calendarEvent, zone),
                    calendarEvent.Time,
                    CalendarEventStatus.Cancelled,
                    IsOverride: false)]
                : [];
        }

        var expanded = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            context.From,
            context.To,
            CalendarLimits.MaxOccurrencesPerExpansion);
        truncated |= expanded.Truncated;
        if (calendarEvent.Status != CalendarEventStatus.Cancelled)
        {
            return expanded.Occurrences;
        }

        return expanded.Occurrences
            .Select(item => item with { Status = CalendarEventStatus.Cancelled })
            .ToArray();
    }

    private static CalendarEntryCandidate BuildEntry(
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent,
        CalendarOccurrence occurrence,
        bool detailsVisible,
        bool editable,
        CalendarEntriesContext context)
    {
        var timed = occurrence.Time as CalendarEventTime.Timed;
        var allDay = occurrence.Time as CalendarEventTime.AllDay;
        var zone = PlatformTimeZones.Find(calendarEvent.TimeZone);
        var sortAt = AllDaySortInstant(allDay, zone, timed);
        var entryId = CalendarEntryIds.Create(
            CalendarEntryTypes.NativeEvent,
            calendarEvent.EventId,
            occurrence.OccurrenceKey);
        var source = new PlatformCalendarEntriesSourceDto(
            CalendarEntryTypes.NativeEvent,
            calendarEvent.EventId,
            CalendarId: calendar.CalendarId,
            ProjectId: calendar.ProjectId);
        if (!detailsVisible)
        {
            return new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    entryId,
                    CalendarEntryTypes.NativeEvent,
                    source,
                    "Busy",
                    timed?.StartAt,
                    timed?.EndAt,
                    PointInTime: false,
                    AllDay: occurrence.Time.IsAllDay,
                    allDay?.StartDate,
                    allDay?.EndDateExclusive,
                    calendarEvent.TimeZone,
                    StatusToken(occurrence.Status),
                    "event",
                    "busy",
                    DeepLink: null,
                    EditableInCalendar: false,
                    CalendarEntryActions.Native(editable: false),
                    calendarEvent.Version),
                sortAt);
        }

        var title = calendarEvent.Exceptions
            .FirstOrDefault(exception => string.Equals(
                exception.OccurrenceKey,
                occurrence.OccurrenceKey,
                StringComparison.Ordinal))
            ?.Title
            ?? calendarEvent.Title;
        return new CalendarEntryCandidate(
            new PlatformCalendarEntryDto(
                entryId,
                CalendarEntryTypes.NativeEvent,
                source,
                title,
                timed?.StartAt,
                timed?.EndAt,
                PointInTime: false,
                AllDay: occurrence.Time.IsAllDay,
                allDay?.StartDate,
                allDay?.EndDateExclusive,
                calendarEvent.TimeZone,
                StatusToken(occurrence.Status),
                "event",
                "details",
                $"/calendar?event={Uri.EscapeDataString(calendarEvent.EventId)}",
                editable,
                CalendarEntryActions.Native(editable),
                calendarEvent.Version),
            sortAt);
    }

    private static DateTimeOffset AllDaySortInstant(
        CalendarEventTime.AllDay? allDay,
        TimeZoneInfo zone,
        CalendarEventTime.Timed? timed)
    {
        if (timed is not null)
        {
            return timed.StartAt.ToUniversalTime();
        }

        if (allDay is null)
        {
            return DateTimeOffset.MaxValue;
        }

        return PlatformTimeZones.ResolveLocal(
            zone,
            allDay.StartDate.ToDateTime(TimeOnly.MinValue));
    }

    private static bool Overlaps(
        CalendarEventTime time,
        TimeZoneInfo zone,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        if (time is CalendarEventTime.Timed timed)
        {
            return timed.StartAt < to && timed.EndAt > from;
        }

        var allDay = (CalendarEventTime.AllDay)time;
        var start = PlatformTimeZones.ResolveLocal(
            zone,
            allDay.StartDate.ToDateTime(TimeOnly.MinValue));
        var end = PlatformTimeZones.ResolveLocal(
            zone,
            allDay.EndDateExclusive.ToDateTime(TimeOnly.MinValue));
        return start < to && end > from;
    }

    private static string SingleOccurrenceKey(
        CalendarEventRecord calendarEvent,
        TimeZoneInfo zone)
    {
        if (calendarEvent.Time is CalendarEventTime.Timed timed)
        {
            var local = TimeZoneInfo.ConvertTime(timed.StartAt, zone).DateTime;
            return local
                .AddTicks(-(local.Ticks % TimeSpan.TicksPerSecond))
                .ToString(
                    "yyyyMMdd'T'HHmmss",
                    System.Globalization.CultureInfo.InvariantCulture);
        }

        var allDay = (CalendarEventTime.AllDay)calendarEvent.Time;
        return allDay.StartDate.ToString(
            "yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string StatusToken(CalendarEventStatus status) => status switch
    {
        CalendarEventStatus.Tentative => "tentative",
        CalendarEventStatus.Cancelled => "cancelled",
        _ => "confirmed",
    };
}
