using System.Globalization;
using StoryForge.Core.Time;

namespace StoryForge.Calendar;

/// <summary>
/// Field selection for rendering. Defaults include the full event details for
/// authenticated export. Feed selection must explicitly opt in to optional
/// description, location and reminder fields and must leave meetingUrl off.
/// </summary>
public sealed record ICalendarRenderOptions(
    bool IncludeDescription = true,
    bool IncludeLocation = true,
    bool IncludeReminders = true,
    bool IncludeMeetingUrl = false,
    bool UseOccurrenceUid = true);

/// <summary>
/// Deterministic iCalendar primitives for export and feeds. Timestamps come
/// from stored event fields, UIDs derive from stable event/occurrence ids, and
/// all text is escaped, folded at 75 octets and terminated with CRLF.
/// </summary>
public static class ICalendarRenderer
{
    public const string ProductId = "-//StoryForge//Platform Calendar 1.0//EN";

    public static string StableUid(string eventId, string? occurrenceKey = null)
    {
        var cleanId = CalendarValidation.RequireId(eventId, "eventId");
        if (string.IsNullOrEmpty(occurrenceKey))
        {
            return $"{cleanId}@storyforge";
        }

        if (occurrenceKey.Length > 32
            || !occurrenceKey.All(character => char.IsAsciiLetterOrDigit(character)))
        {
            throw new CalendarValidationException("occurrenceKey is invalid for a stable UID.");
        }

        return $"{cleanId}.{occurrenceKey}@storyforge";
    }

    public static string RenderVAlarm(CalendarReminder reminder)
    {
        var minutes = CalendarParticipants.ValidateReminderOffset(reminder);
        return ICalendarText.FoldLines(ValarmLines(minutes));
    }

    public static string RenderVEvent(
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent,
        CalendarOccurrence? occurrence = null,
        ICalendarRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(calendarEvent);
        options ??= new ICalendarRenderOptions();
        var normalizedCalendar = CalendarValidation.ValidateCalendar(calendar);
        var normalized = CalendarValidation.ValidateEvent(calendarEvent, normalizedCalendar);
        CalendarEventTime? occurrenceTime = null;
        if (occurrence is not null)
        {
            if (!string.Equals(occurrence.EventId, normalized.EventId, StringComparison.Ordinal))
            {
                throw new CalendarValidationException("Occurrence eventId must match the event.");
            }

            if (occurrence.Time is null)
            {
                throw new CalendarValidationException("Occurrence time is required.");
            }

            if (!Enum.IsDefined(occurrence.Status))
            {
                throw new CalendarValidationException("Occurrence status is not supported.");
            }

            ValidateOccurrenceKey(normalized, occurrence.OccurrenceKey);
            occurrenceTime = CalendarTiming.ValidateShape(occurrence.Time, "occurrenceTime");
        }

        var time = occurrenceTime ?? normalized.Time;
        var status = occurrence?.Status ?? normalized.Status;
        var uid = occurrence is not null && options.UseOccurrenceUid
            ? StableUid(normalized.EventId, occurrence.OccurrenceKey)
            : StableUid(normalized.EventId);
        var zone = PlatformTimeZones.Find(normalized.TimeZone);
        var lines = new List<string>();
        AddVEventLines(
            lines,
            uid,
            normalized,
            time,
            status,
            zone,
            options,
            occurrence,
            exception: null);
        return ICalendarText.FoldLines(lines);
    }

    public static string RenderVEventOverride(
        CalendarRecord calendar,
        CalendarEventRecord series,
        CalendarOccurrenceException occurrenceException,
        ICalendarRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(occurrenceException);
        if (occurrenceException.Action != CalendarOccurrenceExceptionAction.Modified)
        {
            throw new CalendarValidationException("Only a modified occurrence renders a VEVENT override.");
        }

        options ??= new ICalendarRenderOptions();
        var normalizedCalendar = CalendarValidation.ValidateCalendar(calendar);
        var normalized = CalendarValidation.ValidateEvent(series, normalizedCalendar);
        var exception = normalized.Exceptions.FirstOrDefault(item =>
            string.Equals(item.OccurrenceKey, occurrenceException.OccurrenceKey, StringComparison.Ordinal));
        if (exception is null || exception.Action != CalendarOccurrenceExceptionAction.Modified)
        {
            throw new CalendarValidationException(
                "occurrenceException must match a validated modified exception on the event.");
        }

        var time = exception.ReplacementTime!;
        var zone = PlatformTimeZones.Find(normalized.TimeZone);
        var uid = StableUid(normalized.EventId);
        var lines = new List<string>();
        AddVEventLines(
            lines,
            uid,
            normalized,
            time,
            normalized.Status,
            zone,
            options,
            occurrence: null,
            exception: exception,
            includeRecurrence: false,
            appendRecurrenceId: true);
        return ICalendarText.FoldLines(lines);
    }

    public static string RenderVCalendar(
        IEnumerable<string> components,
        string? calendarName = null,
        bool includeFeedHints = false)
    {
        ArgumentNullException.ThrowIfNull(components);
        var builder = new System.Text.StringBuilder();
        var header = new List<string>
        {
            "BEGIN:VCALENDAR",
            "VERSION:2.0",
            $"PRODID:{ProductId}",
            "CALSCALE:GREGORIAN",
            "METHOD:PUBLISH",
        };
        if (!string.IsNullOrWhiteSpace(calendarName))
        {
            header.Add($"X-WR-CALNAME:{ICalendarText.Escape(calendarName)}");
        }

        if (includeFeedHints)
        {
            header.Add("REFRESH-INTERVAL;VALUE=DURATION:PT1H");
            header.Add("X-PUBLISHED-TTL:PT1H");
        }

        builder.Append(ICalendarText.FoldLines(header));
        foreach (var component in components)
        {
            if (string.IsNullOrEmpty(component))
            {
                throw new CalendarValidationException("Calendar components must not be empty.");
            }

            builder.Append(component);
            if (!component.EndsWith("\r\n", StringComparison.Ordinal))
            {
                builder.Append("\r\n");
            }
        }

        builder.Append(ICalendarText.FoldLines(["END:VCALENDAR"]));
        return builder.ToString();
    }

    private static void AddVEventLines(
        List<string> lines,
        string uid,
        CalendarEventRecord normalized,
        CalendarEventTime time,
        CalendarEventStatus status,
        TimeZoneInfo zone,
        ICalendarRenderOptions options,
        CalendarOccurrence? occurrence,
        CalendarOccurrenceException? exception,
        bool includeRecurrence = true,
        bool appendRecurrenceId = false)
    {
        lines.Add("BEGIN:VEVENT");
        lines.Add($"UID:{uid}");
        lines.Add($"SEQUENCE:{Invariant(normalized.Sequence)}");
        lines.Add($"DTSTAMP:{FormatUtc(normalized.CancelledAt ?? normalized.UpdatedAt)}");
        if (appendRecurrenceId && exception is not null)
        {
            lines.Add(FormatRecurrenceId(normalized, exception.OccurrenceKey));
        }
        else if (occurrence is not null
            && !options.UseOccurrenceUid
            && normalized.Recurrence is not null)
        {
            lines.Add(FormatRecurrenceId(normalized, occurrence.OccurrenceKey));
        }

        if (time is CalendarEventTime.Timed timed)
        {
            lines.Add(
                $"DTSTART;TZID={normalized.TimeZone}:{FormatLocal(timed.StartAt, zone)}");
            lines.Add(
                $"DTEND;TZID={normalized.TimeZone}:{FormatLocal(timed.EndAt, zone)}");
        }
        else
        {
            var allDay = (CalendarEventTime.AllDay)time;
            lines.Add($"DTSTART;VALUE=DATE:{FormatDate(allDay.StartDate)}");
            lines.Add($"DTEND;VALUE=DATE:{FormatDate(allDay.EndDateExclusive)}");
        }

        if (includeRecurrence && occurrence is null && normalized.Recurrence is not null)
        {
            lines.Add(FormatRecurrenceRule(normalized.Recurrence));
            foreach (var cancelled in normalized.Exceptions.Where(item =>
                         item.Action == CalendarOccurrenceExceptionAction.Cancelled))
            {
                lines.Add(FormatExceptionLine("EXDATE", normalized, cancelled.OccurrenceKey));
            }
        }

        var title = exception?.Title ?? normalized.Title;
        lines.Add($"SUMMARY:{ICalendarText.Escape(title)}");
        var description = exception?.Description ?? normalized.Description;
        if (options.IncludeDescription && description is not null)
        {
            lines.Add($"DESCRIPTION:{ICalendarText.Escape(description)}");
        }

        var location = exception?.Location ?? normalized.Location;
        if (options.IncludeLocation && location is not null)
        {
            lines.Add($"LOCATION:{ICalendarText.Escape(location)}");
        }

        var meetingUrl = exception?.MeetingUrl ?? normalized.MeetingUrl;
        if (options.IncludeMeetingUrl && meetingUrl is not null)
        {
            lines.Add($"URL:{meetingUrl}");
        }

        lines.Add($"STATUS:{StatusToken(status)}");
        if (normalized.Visibility == CalendarEventVisibility.Private)
        {
            lines.Add("CLASS:PRIVATE");
        }

        if (options.IncludeReminders)
        {
            var reminders = exception?.Reminders ?? normalized.Reminders;
            foreach (var reminder in reminders)
            {
                lines.AddRange(ValarmLines(CalendarParticipants.ValidateReminderOffset(reminder)));
            }
        }

        lines.Add("END:VEVENT");
    }

    private static IEnumerable<string> ValarmLines(int minutes)
    {
        yield return "BEGIN:VALARM";
        yield return "ACTION:DISPLAY";
        yield return "DESCRIPTION:Reminder";
        yield return $"TRIGGER:{(minutes == 0 ? "PT0M" : $"-PT{Invariant(minutes)}M")}";
        yield return "END:VALARM";
    }

    private static string FormatRecurrenceRule(CalendarRecurrenceRule rule)
    {
        var parts = new List<string>
        {
            $"FREQ={(rule.Frequency == CalendarRecurrenceFrequency.Daily ? "DAILY" : "WEEKLY")}",
        };
        if (rule.Interval != 1)
        {
            parts.Add($"INTERVAL={Invariant(rule.Interval)}");
        }

        if (rule.Frequency == CalendarRecurrenceFrequency.Weekly && rule.ByDay.Count > 0)
        {
            parts.Add("BYDAY=" + string.Join(
                ",",
                rule.ByDay
                    .OrderBy(CalendarSchedule.WeekdayMondayIndex)
                    .Select(CalendarSchedule.WeekdayToken)));
        }

        if (rule.Count is { } count)
        {
            parts.Add($"COUNT={Invariant(count)}");
        }
        else if (rule.Until is CalendarRecurrenceUntil.LocalDate localDate)
        {
            parts.Add($"UNTIL={FormatDate(localDate.Date)}");
        }
        else if (rule.Until is CalendarRecurrenceUntil.UtcInstant instant)
        {
            parts.Add($"UNTIL={FormatUtc(instant.Utc)}");
        }

        return "RRULE:" + string.Join(";", parts);
    }

    private static string FormatRecurrenceId(CalendarEventRecord normalized, string occurrenceKey)
    {
        if (normalized.Time is CalendarEventTime.AllDay)
        {
            if (!CalendarSchedule.TryParseAllDayKey(occurrenceKey, out _))
            {
                throw new CalendarValidationException("occurrenceKey is invalid for an all-day recurrence id.");
            }

            return $"RECURRENCE-ID;VALUE=DATE:{occurrenceKey}";
        }

        if (!CalendarSchedule.TryParseTimedKey(occurrenceKey, out _))
        {
            throw new CalendarValidationException("occurrenceKey is invalid for a timed recurrence id.");
        }

        return $"RECURRENCE-ID;TZID={normalized.TimeZone}:{occurrenceKey}";
    }

    private static string FormatExceptionLine(
        string property,
        CalendarEventRecord normalized,
        string occurrenceKey)
    {
        if (normalized.Time is CalendarEventTime.AllDay)
        {
            if (!CalendarSchedule.TryParseAllDayKey(occurrenceKey, out _))
            {
                throw new CalendarValidationException("occurrenceKey is invalid for an all-day exception.");
            }

            return $"{property};VALUE=DATE:{occurrenceKey}";
        }

        if (!CalendarSchedule.TryParseTimedKey(occurrenceKey, out _))
        {
            throw new CalendarValidationException("occurrenceKey is invalid for a timed exception.");
        }

        return $"{property};TZID={normalized.TimeZone}:{occurrenceKey}";
    }

    private static string FormatUtc(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string FormatLocal(DateTimeOffset instant, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(instant.ToUniversalTime(), zone);
        return local.DateTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
    }

    private static string FormatDate(DateOnly date) =>
        date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static void ValidateOccurrenceKey(CalendarEventRecord normalized, string occurrenceKey)
    {
        var valid = normalized.Time is CalendarEventTime.AllDay
            ? CalendarSchedule.TryParseAllDayKey(occurrenceKey, out _)
            : CalendarSchedule.TryParseTimedKey(occurrenceKey, out _);
        if (!valid)
        {
            throw new CalendarValidationException("Occurrence key does not match the event timing kind.");
        }
    }

    private static string StatusToken(CalendarEventStatus status) => status switch
    {
        CalendarEventStatus.Tentative => "TENTATIVE",
        CalendarEventStatus.Confirmed => "CONFIRMED",
        CalendarEventStatus.Cancelled => "CANCELLED",
        _ => throw new CalendarValidationException("Event status is not supported."),
    };

    private static string Invariant(int value) =>
        value.ToString(CultureInfo.InvariantCulture);
}
