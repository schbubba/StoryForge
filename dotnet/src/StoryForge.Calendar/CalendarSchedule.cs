using System.Globalization;
using StoryForge.Core.Time;

namespace StoryForge.Calendar;

/// <summary>
/// Shared local-date and occurrence-key rules for recurrence validation,
/// expansion and rendering. All dates and wall times use the event's explicit
/// IANA zone.
/// </summary>
internal static class CalendarSchedule
{
    private static readonly IReadOnlyDictionary<string, DayOfWeek> WeekdayTokens =
        new Dictionary<string, DayOfWeek>(StringComparer.Ordinal)
        {
            ["MO"] = DayOfWeek.Monday,
            ["TU"] = DayOfWeek.Tuesday,
            ["WE"] = DayOfWeek.Wednesday,
            ["TH"] = DayOfWeek.Thursday,
            ["FR"] = DayOfWeek.Friday,
            ["SA"] = DayOfWeek.Saturday,
            ["SU"] = DayOfWeek.Sunday,
        };

    private static readonly IReadOnlyDictionary<DayOfWeek, string> WeekdayNames =
        WeekdayTokens.ToDictionary(pair => pair.Value, pair => pair.Key);

    public static bool TryParseWeekdayToken(string token, out DayOfWeek day) =>
        WeekdayTokens.TryGetValue(token, out day);

    public static string WeekdayToken(DayOfWeek day) => WeekdayNames[day];

    public static DateTime StartLocalWall(CalendarEventTime.Timed timed, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(timed.StartAt.ToUniversalTime(), zone).DateTime;

    public static DateOnly StartDate(CalendarEventTime time, TimeZoneInfo zone) =>
        time is CalendarEventTime.Timed timed
            ? DateOnly.FromDateTime(StartLocalWall(timed, zone))
            : ((CalendarEventTime.AllDay)time).StartDate;

    public static DateTime TruncateToSeconds(DateTime value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond), value.Kind);

    public static TimeSpan TruncateToSeconds(TimeSpan value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond));

    public static string TimedOccurrenceKey(DateTime localWall) =>
        TruncateToSeconds(localWall).ToString(
            "yyyyMMdd'T'HHmmss",
            CultureInfo.InvariantCulture);

    public static string AllDayOccurrenceKey(DateOnly date) =>
        date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    public static bool TryParseTimedKey(string? value, out DateTime localWall) =>
        DateTime.TryParseExact(
            value,
            "yyyyMMdd'T'HHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out localWall);

    public static bool TryParseAllDayKey(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value,
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    public static int WeekdayMondayIndex(DayOfWeek day) => ((int)day + 6) % 7;

    public static DateOnly MondayOfWeek(DateOnly date) =>
        date.AddDays(-WeekdayMondayIndex(date.DayOfWeek));

    public static IReadOnlyList<DayOfWeek> EffectiveWeekdays(
        CalendarRecurrenceRule rule,
        DateOnly startDate) =>
        rule.ByDay.Count > 0 ? rule.ByDay : [startDate.DayOfWeek];

    public static IEnumerable<DateOnly> EnumerateDatesFromStart(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        int maxOccurrences)
    {
        if (maxOccurrences <= 0)
        {
            yield break;
        }

        if (rule.Frequency == CalendarRecurrenceFrequency.Daily)
        {
            for (var index = 0; index < maxOccurrences; index++)
            {
                yield return startDate.AddDays(index * rule.Interval);
            }

            yield break;
        }

        var anchorWeek = MondayOfWeek(startDate);
        var weekdays = EffectiveWeekdays(rule, startDate)
            .OrderBy(WeekdayMondayIndex)
            .ToArray();
        var emitted = 0;
        for (var week = 0; emitted < maxOccurrences; week++)
        {
            var weekStart = anchorWeek.AddDays(week * rule.Interval * 7);
            var dates = new List<DateOnly>();
            foreach (var weekday in weekdays)
            {
                var date = weekStart.AddDays(WeekdayMondayIndex(weekday));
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
            foreach (var date in dates)
            {
                yield return date;
                emitted++;
                if (emitted >= maxOccurrences)
                {
                    yield break;
                }
            }
        }
    }

    public static bool MatchesDatePattern(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly candidateDate)
    {
        if (candidateDate < startDate)
        {
            return false;
        }

        if (rule.Frequency == CalendarRecurrenceFrequency.Daily)
        {
            return (candidateDate.DayNumber - startDate.DayNumber) % rule.Interval == 0;
        }

        // DTSTART is always the first occurrence, even when BYDAY does not name
        // its weekday. Later selected weekdays follow active-week intervals.
        if (candidateDate == startDate)
        {
            return true;
        }

        var anchorWeek = MondayOfWeek(startDate);
        var candidateWeek = MondayOfWeek(candidateDate);
        var weekOffsetDays = candidateWeek.DayNumber - anchorWeek.DayNumber;
        if (weekOffsetDays < 0 || weekOffsetDays % (7 * rule.Interval) != 0)
        {
            return false;
        }

        return EffectiveWeekdays(rule, startDate).Contains(candidateDate.DayOfWeek);
    }

    public static bool MatchesDateWithCount(
        CalendarRecurrenceRule rule,
        DateOnly startDate,
        DateOnly candidateDate)
    {
        if (!MatchesDatePattern(rule, startDate, candidateDate))
        {
            return false;
        }

        if (rule.Count is not { } count)
        {
            return true;
        }

        foreach (var date in EnumerateDatesFromStart(rule, startDate, count))
        {
            if (date == candidateDate)
            {
                return true;
            }

            if (date > candidateDate)
            {
                return false;
            }
        }

        return false;
    }

    public static bool IsOccurrenceKeyInSeries(
        CalendarRecurrenceRule rule,
        CalendarEventTime masterTime,
        TimeZoneInfo zone,
        string occurrenceKey)
    {
        if (masterTime is CalendarEventTime.AllDay allDay)
        {
            if (!TryParseAllDayKey(occurrenceKey, out var date)
                || !MatchesDateWithCount(rule, allDay.StartDate, date))
            {
                return false;
            }

            return rule.Until switch
            {
                null => true,
                CalendarRecurrenceUntil.LocalDate localUntil => date <= localUntil.Date,
                _ => false,
            };
        }

        if (masterTime is not CalendarEventTime.Timed timed
            || !TryParseTimedKey(occurrenceKey, out var localWall))
        {
            return false;
        }

        var startWall = StartLocalWall(timed, zone);
        if (TruncateToSeconds(localWall.TimeOfDay)
                != TruncateToSeconds(startWall.TimeOfDay)
            || !MatchesDateWithCount(
                rule,
                DateOnly.FromDateTime(startWall),
                DateOnly.FromDateTime(localWall)))
        {
            return false;
        }

        if (rule.Until is null)
        {
            return true;
        }

        if (rule.Until is not CalendarRecurrenceUntil.UtcInstant until)
        {
            return false;
        }

        var resolved = PlatformTimeZones.ResolveLocal(zone, localWall);
        return resolved <= until.Utc.ToUniversalTime();
    }
}
