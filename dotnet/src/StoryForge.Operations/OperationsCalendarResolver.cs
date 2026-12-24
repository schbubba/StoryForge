using System.Globalization;

namespace StoryForge.Operations;

/// <summary>
/// DST-safe calendar resolver. All public methods use the calendar's explicit
/// IANA zone and never the host operating-system time zone. The DST policy is
/// documented in the Phase 4 gate decisions: nonexistent local times resolve
/// to the first valid instant at or after the requested wall time; repeated
/// local times resolve to the first occurrence; continuous windows keep their
/// resolved wall-clock end.
/// </summary>
public static class OperationsCalendarResolver
{
    public const int HorizonDays = 3660;

    public static DateTimeOffset ResolveLocal(
        TimeZoneInfo zone,
        DateOnly date,
        int minutesFromMidnight)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)
            .AddMinutes(minutesFromMidnight);
        if (zone.IsInvalidTime(local))
        {
            var candidate = local;
            for (var step = 0; step < 24 * 60 && zone.IsInvalidTime(candidate); step++)
            {
                candidate = candidate.AddMinutes(1);
            }

            local = candidate;
        }

        if (zone.IsAmbiguousTime(local))
        {
            var offset = zone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(
                    DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
                    offset)
                .ToUniversalTime();
        }

        return new DateTimeOffset(
                TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
                    zone))
            .ToUniversalTime();
    }

    public static IReadOnlyList<OperationsCalendarInterval> GetOpenWindows(
        OperationsCalendarRecord calendar,
        DateOnly localDate)
    {
        if (OperationsCalendarValidation.IsClosedOn(calendar, localDate))
        {
            return [];
        }

        var dateText = localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var overrideItem = calendar.DateOverrides.FirstOrDefault(item =>
            string.Equals(item.Date, dateText, StringComparison.Ordinal));
        var windows = new List<OperationsCalendarTimeWindow>();
        if (overrideItem is not null)
        {
            windows.AddRange(overrideItem.Windows);
        }
        else
        {
            var day = OperationsCalendarValidation.DayToken(localDate);
            windows.AddRange(calendar.WeeklyWindows
                .Where(item => string.Equals(item.DayOfWeek, day, StringComparison.Ordinal))
                .Select(item => new OperationsCalendarTimeWindow(item.Start, item.End)));
        }

        foreach (var exceptionItem in calendar.DatedExceptions.Where(item =>
                     string.Equals(item.Date, dateText, StringComparison.Ordinal)))
        {
            windows.AddRange(exceptionItem.Windows);
        }

        if (windows.Count == 0)
        {
            return [];
        }

        var zone = OperationsTimeZones.Find(calendar.TimeZone);
        var intervals = new List<OperationsCalendarInterval>();
        foreach (var window in windows)
        {
            var start = ResolveLocal(
                zone,
                localDate,
                OperationsCalendarValidation.ToMinutes(window.Start, "window.start"));
            var end = ResolveLocal(
                zone,
                localDate,
                OperationsCalendarValidation.ToMinutes(window.End, "window.end"));
            if (end <= start)
            {
                continue;
            }

            intervals.Add(new OperationsCalendarInterval(start, end));
        }

        intervals.Sort((left, right) => left.StartUtc.CompareTo(right.StartUtc));
        var merged = new List<OperationsCalendarInterval>();
        foreach (var interval in intervals)
        {
            if (merged.Count > 0 && interval.StartUtc <= merged[^1].EndUtc)
            {
                var previous = merged[^1];
                if (interval.EndUtc > previous.EndUtc)
                {
                    merged[^1] = previous with { EndUtc = interval.EndUtc };
                }

                continue;
            }

            merged.Add(interval);
        }

        return merged;
    }

    public static bool IsOpenAt(OperationsCalendarRecord calendar, DateTimeOffset instant)
    {
        var zone = OperationsTimeZones.Find(calendar.TimeZone);
        var local = TimeZoneInfo.ConvertTime(instant.ToUniversalTime(), zone);
        var windows = GetOpenWindows(calendar, DateOnly.FromDateTime(local.DateTime));
        return windows.Any(window =>
            window.StartUtc <= instant.ToUniversalTime()
            && instant.ToUniversalTime() < window.EndUtc);
    }

    public static bool IsWindowWithinOpenHours(
        OperationsCalendarRecord calendar,
        DateTimeOffset start,
        DateTimeOffset end)
    {
        var startUtc = start.ToUniversalTime();
        var endUtc = end.ToUniversalTime();
        if (endUtc <= startUtc)
        {
            return false;
        }

        var zone = OperationsTimeZones.Find(calendar.TimeZone);
        var firstDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(startUtc, zone).DateTime);
        var lastDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(endUtc, zone).DateTime);
        if (lastDate.DayNumber - firstDate.DayNumber > 366)
        {
            return false;
        }

        var intervals = new List<OperationsCalendarInterval>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            intervals.AddRange(GetOpenWindows(calendar, date));
        }

        intervals.Sort((left, right) => left.StartUtc.CompareTo(right.StartUtc));
        var merged = new List<OperationsCalendarInterval>();
        foreach (var interval in intervals)
        {
            if (merged.Count > 0 && interval.StartUtc <= merged[^1].EndUtc)
            {
                var previous = merged[^1];
                if (interval.EndUtc > previous.EndUtc)
                {
                    merged[^1] = previous with { EndUtc = interval.EndUtc };
                }

                continue;
            }

            merged.Add(interval);
        }

        return merged.Any(interval =>
            interval.StartUtc <= startUtc && endUtc <= interval.EndUtc);
    }

    public static DateTimeOffset AddBusinessDays(
        OperationsCalendarRecord calendar,
        DateTimeOffset anchor,
        int businessDays)
    {
        if (businessDays < 1 || businessDays > HorizonDays)
        {
            throw new OperationsValidationException(
                $"businessDays must be between 1 and {HorizonDays}.");
        }

        var zone = OperationsTimeZones.Find(calendar.TimeZone);
        var anchorUtc = anchor.ToUniversalTime();
        var localDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(anchorUtc, zone).DateTime);
        var counted = 0;
        for (var offset = 0; offset <= HorizonDays; offset++)
        {
            var date = localDate.AddDays(offset);
            var windows = GetOpenWindows(calendar, date);
            if (windows.Count == 0)
            {
                continue;
            }

            DateTimeOffset due;
            if (offset == 0)
            {
                var remaining = windows
                    .Where(window => window.EndUtc > anchorUtc)
                    .ToArray();
                if (remaining.Length == 0)
                {
                    continue;
                }

                due = remaining[^1].EndUtc;
            }
            else
            {
                due = windows[^1].EndUtc;
            }

            counted++;
            if (counted == businessDays)
            {
                return due;
            }
        }

        throw new OperationsValidationException(
            "The governing calendar has no open business day within 10 years of the anchor.");
    }

    public static DateTimeOffset AddBusinessHours(
        OperationsCalendarRecord calendar,
        DateTimeOffset anchor,
        int businessHours)
    {
        if (businessHours < 1 || businessHours > HorizonDays * 24)
        {
            throw new OperationsValidationException(
                $"businessHours must be between 1 and {HorizonDays * 24}.");
        }

        var zone = OperationsTimeZones.Find(calendar.TimeZone);
        var cursor = anchor.ToUniversalTime();
        var localDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(cursor, zone).DateTime);
        var remainingTicks = businessHours * TimeSpan.TicksPerHour;
        for (var offset = 0; offset <= HorizonDays; offset++)
        {
            var date = localDate.AddDays(offset);
            foreach (var window in GetOpenWindows(calendar, date))
            {
                if (window.EndUtc <= cursor)
                {
                    continue;
                }

                var start = window.StartUtc > cursor ? window.StartUtc : cursor;
                var availableTicks = (window.EndUtc - start).Ticks;
                if (availableTicks >= remainingTicks)
                {
                    return start.AddTicks(remainingTicks).ToUniversalTime();
                }

                remainingTicks -= availableTicks;
            }
        }

        throw new OperationsValidationException(
            "The governing calendar has no open business hours within 10 years of the anchor.");
    }
}
