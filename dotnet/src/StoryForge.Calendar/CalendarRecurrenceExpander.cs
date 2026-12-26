using StoryForge.Core.Time;

namespace StoryForge.Calendar;

/// <summary>
/// Deterministic recurrence expansion for the first-release DAILY/WEEKLY subset.
/// Series dates and wall times stay in the event's explicit IANA zone, DST uses
/// <see cref="PlatformTimeZones"/>, overrides keep their original occurrence
/// key, and every call is bounded by a window and an occurrence cap.
/// </summary>
public static class CalendarRecurrenceExpander
{
    public static bool IsOccurrenceKeyInSeries(
        CalendarRecord calendar,
        CalendarEventRecord series,
        string? occurrenceKey)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(series);
        var validatedCalendar = CalendarValidation.ValidateCalendar(calendar);
        var validated = CalendarValidation.ValidateEvent(series, validatedCalendar);
        var key = occurrenceKey?.Trim();
        if (validated.Recurrence is null || string.IsNullOrEmpty(key))
        {
            return false;
        }

        var zone = PlatformTimeZones.Find(validated.TimeZone);
        return CalendarSchedule.IsOccurrenceKeyInSeries(
            validated.Recurrence,
            validated.Time,
            zone,
            key);
    }

    public static CalendarExpansionResult Expand(
        CalendarRecord calendar,
        CalendarEventRecord series,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        int maxOccurrences = CalendarLimits.MaxOccurrencesPerExpansion)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(series);
        if (maxOccurrences < 1
            || maxOccurrences > CalendarLimits.MaxOccurrencesPerExpansion)
        {
            throw new CalendarValidationException(
                $"maxOccurrences must be between 1 and {CalendarLimits.MaxOccurrencesPerExpansion}.");
        }

        var validatedCalendar = CalendarValidation.ValidateCalendar(calendar);
        var validated = CalendarValidation.ValidateEvent(series, validatedCalendar);
        var startUtc = windowStartUtc.ToUniversalTime();
        var endUtc = windowEndUtc.ToUniversalTime();
        if (endUtc <= startUtc)
        {
            throw new CalendarValidationException("windowEnd must be after windowStart.");
        }

        if (endUtc - startUtc > TimeSpan.FromDays(CalendarLimits.MaxExpansionWindowDays))
        {
            throw new CalendarValidationException(
                $"The expansion window must be at most {CalendarLimits.MaxExpansionWindowDays} days.");
        }

        if (validated.Status == CalendarEventStatus.Cancelled)
        {
            return new CalendarExpansionResult([], false);
        }

        var zone = PlatformTimeZones.Find(validated.TimeZone);
        if (validated.Recurrence is null)
        {
            return ExpandSingle(validated, zone, startUtc, endUtc);
        }

        return ExpandSeries(validated, zone, startUtc, endUtc, maxOccurrences);
    }

    private static CalendarExpansionResult ExpandSingle(
        CalendarEventRecord series,
        TimeZoneInfo zone,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        var key = series.Time is CalendarEventTime.Timed timed
            ? CalendarSchedule.TimedOccurrenceKey(CalendarSchedule.StartLocalWall(timed, zone))
            : CalendarSchedule.AllDayOccurrenceKey(
                ((CalendarEventTime.AllDay)series.Time).StartDate);
        if (!Overlaps(series.Time, zone, windowStartUtc, windowEndUtc))
        {
            return new CalendarExpansionResult([], false);
        }

        var occurrence = new CalendarOccurrence(
            series.EventId,
            key,
            series.Time,
            series.Status,
            IsOverride: false);
        return new CalendarExpansionResult([occurrence], false);
    }

    private static CalendarExpansionResult ExpandSeries(
        CalendarEventRecord series,
        TimeZoneInfo zone,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        int maxOccurrences)
    {
        var rule = series.Recurrence!;
        var startDate = CalendarSchedule.StartDate(series.Time, zone);
        var (searchStartDate, searchEndDate) = SearchDates(
            series.Time,
            zone,
            windowStartUtc,
            windowEndUtc);
        var exceptions = series.Exceptions
            .ToDictionary(item => item.OccurrenceKey, StringComparer.Ordinal);
        var occurrences = new Dictionary<string, CalendarOccurrence>(StringComparer.Ordinal);
        foreach (var candidateDate in CandidateDates(rule, startDate, searchStartDate, searchEndDate))
        {
            var key = BuildOccurrenceTime(
                series.Time,
                zone,
                candidateDate,
                out var occurrenceTime);
            if (rule.Until is CalendarRecurrenceUntil.UtcInstant untilUtc
                && occurrenceTime is CalendarEventTime.Timed timed
                && timed.StartAt > untilUtc.Utc.ToUniversalTime())
            {
                break;
            }

            var isOverride = false;
            if (exceptions.TryGetValue(key, out var exception))
            {
                if (exception.Action == CalendarOccurrenceExceptionAction.Cancelled)
                {
                    continue;
                }

                occurrenceTime = exception.ReplacementTime!;
                isOverride = true;
            }

            if (Overlaps(occurrenceTime, zone, windowStartUtc, windowEndUtc))
            {
                occurrences[key] = new CalendarOccurrence(
                    series.EventId,
                    key,
                    occurrenceTime,
                    series.Status,
                    isOverride);
            }
        }

        // A moved occurrence can enter the query window from outside the
        // generated candidate range, so evaluate every modified exception too.
        foreach (var exception in series.Exceptions)
        {
            if (exception.Action != CalendarOccurrenceExceptionAction.Modified
                || occurrences.ContainsKey(exception.OccurrenceKey))
            {
                continue;
            }

            var replacement = exception.ReplacementTime!;
            if (Overlaps(replacement, zone, windowStartUtc, windowEndUtc))
            {
                occurrences[exception.OccurrenceKey] = new CalendarOccurrence(
                    series.EventId,
                    exception.OccurrenceKey,
                    replacement,
                    series.Status,
                    IsOverride: true);
            }
        }

        var sorted = occurrences.Values
            .OrderBy(item => SortInstant(item.Time, zone))
            .ThenBy(item => item.OccurrenceKey, StringComparer.Ordinal)
            .ToArray();
        var truncated = sorted.Length > maxOccurrences;
        return new CalendarExpansionResult(
            truncated ? sorted[..maxOccurrences] : sorted,
            truncated);
    }

    private static (DateOnly SearchStartDate, DateOnly SearchEndDate) SearchDates(
        CalendarEventTime seriesTime,
        TimeZoneInfo zone,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        var windowStartDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(windowStartUtc, zone).DateTime);
        var windowEndDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(windowEndUtc, zone).DateTime);
        if (seriesTime is CalendarEventTime.AllDay allDay)
        {
            var durationDays = allDay.EndDateExclusive.DayNumber - allDay.StartDate.DayNumber;
            return (
                windowStartDate.AddDays(-(durationDays + 1)),
                windowEndDate.AddDays(2));
        }

        var timed = (CalendarEventTime.Timed)seriesTime;
        var startWall = CalendarSchedule.StartLocalWall(timed, zone);
        var endWall = TimeZoneInfo.ConvertTime(timed.EndAt, zone).DateTime;
        var dayOffset = Math.Max(
            0,
            DateOnly.FromDateTime(endWall).DayNumber
                - DateOnly.FromDateTime(startWall).DayNumber);
        return (
            windowStartDate.AddDays(-(dayOffset + 2)),
            windowEndDate.AddDays(2));
    }

    private static string BuildOccurrenceTime(
        CalendarEventTime seriesTime,
        TimeZoneInfo zone,
        DateOnly candidateDate,
        out CalendarEventTime occurrenceTime)
    {
        if (seriesTime is CalendarEventTime.AllDay allDay)
        {
            var durationDays = allDay.EndDateExclusive.DayNumber - allDay.StartDate.DayNumber;
            occurrenceTime = new CalendarEventTime.AllDay(
                candidateDate,
                candidateDate.AddDays(durationDays));
            return CalendarSchedule.AllDayOccurrenceKey(candidateDate);
        }

        var timed = (CalendarEventTime.Timed)seriesTime;
        var startWall = CalendarSchedule.StartLocalWall(timed, zone);
        var endWall = TimeZoneInfo.ConvertTime(timed.EndAt, zone).DateTime;
        var startTimeOfDay = startWall.TimeOfDay;
        var endTimeOfDay = endWall.TimeOfDay;
        var dayOffset = Math.Max(
            0,
            DateOnly.FromDateTime(endWall).DayNumber
                - DateOnly.FromDateTime(startWall).DayNumber);
        var localStart = candidateDate
            .ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)
            .Add(startTimeOfDay);
        var localEnd = candidateDate
            .AddDays(dayOffset)
            .ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)
            .Add(endTimeOfDay);
        var startInstant = PlatformTimeZones.ResolveLocal(zone, localStart);
        var endInstant = PlatformTimeZones.ResolveLocal(zone, localEnd);
        if (endInstant <= startInstant)
        {
            endInstant = startInstant + (timed.EndAt - timed.StartAt);
        }

        occurrenceTime = new CalendarEventTime.Timed(startInstant, endInstant);
        return CalendarSchedule.TimedOccurrenceKey(localStart);
    }

    private static IEnumerable<DateOnly> CandidateDates(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly searchStartDate,
        DateOnly searchEndDate)
    {
        var bounded = rule.Count is not null;
        if (rule.Frequency == CalendarRecurrenceFrequency.Daily)
        {
            return bounded
                ? BoundedDailyDates(rule, startDate, searchStartDate, searchEndDate)
                : OpenDailyDates(rule, startDate, searchStartDate, searchEndDate);
        }

        return bounded
            ? BoundedWeeklyDates(rule, startDate, searchStartDate, searchEndDate)
            : OpenWeeklyDates(rule, startDate, searchStartDate, searchEndDate);
    }

    private static IEnumerable<DateOnly> BoundedDailyDates(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly searchStartDate,
        DateOnly searchEndDate)
    {
        var emitted = 0;
        for (var index = 0; ; index++)
        {
            if (rule.Count is { } count && emitted >= count)
            {
                yield break;
            }

            var date = startDate.AddDays(index * rule.Interval);
            if (date > searchEndDate
                || rule.Until is CalendarRecurrenceUntil.LocalDate until
                && date > until.Date)
            {
                yield break;
            }

            emitted++;
            if (date >= searchStartDate)
            {
                yield return date;
            }
        }
    }

    private static IEnumerable<DateOnly> OpenDailyDates(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly searchStartDate,
        DateOnly searchEndDate)
    {
        var offsetDays = searchStartDate.DayNumber - startDate.DayNumber;
        var startIndex = offsetDays <= 0
            ? 0
            : (offsetDays + rule.Interval - 1) / rule.Interval;
        for (var index = startIndex; ; index++)
        {
            var date = startDate.AddDays(index * rule.Interval);
            if (date > searchEndDate
                || rule.Until is CalendarRecurrenceUntil.LocalDate until
                && date > until.Date)
            {
                yield break;
            }

            if (date >= searchStartDate)
            {
                yield return date;
            }
        }
    }

    private static IEnumerable<DateOnly> BoundedWeeklyDates(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly searchStartDate,
        DateOnly searchEndDate)
    {
        var anchorWeek = CalendarSchedule.MondayOfWeek(startDate);
        var weekdays = CalendarSchedule.EffectiveWeekdays(rule, startDate)
            .OrderBy(CalendarSchedule.WeekdayMondayIndex)
            .ToArray();
        var emitted = 0;
        for (var week = 0; ; week++)
        {
            var weekStart = anchorWeek.AddDays(week * rule.Interval * 7);
            if (weekStart > searchEndDate)
            {
                yield break;
            }

            foreach (var date in WeekDates(weekStart, week, startDate, weekdays))
            {
                if (rule.Count is { } count && emitted >= count)
                {
                    yield break;
                }

                if (rule.Until is CalendarRecurrenceUntil.LocalDate until
                    && date > until.Date)
                {
                    yield break;
                }

                if (date > searchEndDate)
                {
                    yield break;
                }

                emitted++;
                if (date >= searchStartDate)
                {
                    yield return date;
                }
            }
        }
    }

    private static IEnumerable<DateOnly> OpenWeeklyDates(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly searchStartDate,
        DateOnly searchEndDate)
    {
        var anchorWeek = CalendarSchedule.MondayOfWeek(startDate);
        var weekdays = CalendarSchedule.EffectiveWeekdays(rule, startDate)
            .OrderBy(CalendarSchedule.WeekdayMondayIndex)
            .ToArray();
        var searchWeek = CalendarSchedule.MondayOfWeek(searchStartDate);
        var weekIndex = Math.Max(
            0,
            (searchWeek.DayNumber - anchorWeek.DayNumber) / 7);
        var startWeek = weekIndex / rule.Interval;
        for (var week = startWeek; ; week++)
        {
            var weekStart = anchorWeek.AddDays(week * rule.Interval * 7);
            if (weekStart > searchEndDate)
            {
                yield break;
            }

            foreach (var date in WeekDates(weekStart, week, startDate, weekdays))
            {
                if (date > searchEndDate
                    || rule.Until is CalendarRecurrenceUntil.LocalDate until
                    && date > until.Date)
                {
                    yield break;
                }

                if (date >= searchStartDate)
                {
                    yield return date;
                }
            }
        }
    }

    private static IReadOnlyList<DateOnly> WeekDates(
        DateOnly weekStart,
        int week,
        DateOnly startDate,
        IReadOnlyList<DayOfWeek> weekdays)
    {
        var dates = new List<DateOnly>();
        foreach (var weekday in weekdays)
        {
            var date = weekStart.AddDays(CalendarSchedule.WeekdayMondayIndex(weekday));
            if (date >= startDate)
            {
                dates.Add(date);
            }
        }

        if (week == 0 && !dates.Contains(startDate))
        {
            dates.Add(startDate);
        }

        dates.Sort();
        return dates;
    }

    private static bool Overlaps(
        CalendarEventTime time,
        TimeZoneInfo zone,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        if (time is CalendarEventTime.Timed timed)
        {
            return timed.StartAt.ToUniversalTime() < windowEndUtc
                && timed.EndAt.ToUniversalTime() > windowStartUtc;
        }

        if (time is CalendarEventTime.AllDay allDay)
        {
            var start = PlatformTimeZones.ResolveLocal(
                zone,
                allDay.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
            var end = PlatformTimeZones.ResolveLocal(
                zone,
                allDay.EndDateExclusive.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
            return start < windowEndUtc && end > windowStartUtc;
        }

        return false;
    }

    private static DateTimeOffset SortInstant(CalendarEventTime time, TimeZoneInfo zone) =>
        time is CalendarEventTime.Timed timed
            ? timed.StartAt.ToUniversalTime()
            : PlatformTimeZones.ResolveLocal(
                zone,
                ((CalendarEventTime.AllDay)time).StartDate.ToDateTime(
                    TimeOnly.MinValue,
                    DateTimeKind.Unspecified));
}
