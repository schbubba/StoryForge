using System.Globalization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public sealed record OrganizationTimeZoneRecord(
    string OrganizationId,
    string TimeZone,
    DateTimeOffset? UpdatedAt,
    string? UpdatedByUserId);

public sealed record OrganizationTimeZoneChangeResult(
    OrganizationTimeZoneRecord Previous,
    OrganizationTimeZoneRecord Current,
    bool Changed);

public sealed record OperationsCalendarTimeWindow(
    string Start,
    string End);

public sealed record OperationsCalendarWeeklyWindow(
    string DayOfWeek,
    string Start,
    string End);

public sealed record OperationsCalendarDateOverride(
    string Date,
    IReadOnlyList<OperationsCalendarTimeWindow> Windows,
    string? ReasonCode = null);

public sealed record OperationsCalendarDatedException(
    string Date,
    IReadOnlyList<OperationsCalendarTimeWindow> Windows,
    string? ReasonCode = null);

public sealed record OperationsCalendarClosure(
    string StartDate,
    string EndDate,
    string? ReasonCode = null);

public sealed record OperationsCalendarWriteInput(
    string? Name,
    string? Description,
    bool DescriptionSpecified,
    string? TimeZone,
    IReadOnlyList<OperationsCalendarWeeklyWindow>? WeeklyWindows,
    IReadOnlyList<OperationsCalendarDateOverride>? DateOverrides,
    IReadOnlyList<OperationsCalendarDatedException>? DatedExceptions,
    IReadOnlyList<OperationsCalendarClosure>? Closures);

public sealed record OperationsCalendarRecord(
    string CalendarId,
    string OrganizationId,
    string Name,
    string? Description,
    string TimeZone,
    IReadOnlyList<OperationsCalendarWeeklyWindow> WeeklyWindows,
    IReadOnlyList<OperationsCalendarDateOverride> DateOverrides,
    IReadOnlyList<OperationsCalendarDatedException> DatedExceptions,
    IReadOnlyList<OperationsCalendarClosure> Closures,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record OperationsCalendarChangeResult(
    OperationsCalendarRecord? Previous,
    OperationsCalendarRecord? Current,
    IReadOnlyList<string> ChangedFields,
    bool Changed);

public sealed record OperationsCalendarInterval(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc);

public sealed record CommitmentRiskPolicyRecord(
    string OrganizationId,
    string? OperationTypeKey,
    int AtRiskLeadSeconds,
    bool RequireIncompleteWork,
    DateTimeOffset UpdatedAt);

public sealed record CommitmentRiskPolicyChangeResult(
    CommitmentRiskPolicyRecord? Previous,
    CommitmentRiskPolicyRecord Current,
    IReadOnlyList<string> ChangedFields,
    bool Changed);

public sealed record OperationsRiskPolicyViewRecord(
    CommitmentRiskPolicyRecord DefaultPolicy,
    IReadOnlyList<CommitmentRiskPolicyRecord> OperationTypePolicies);

public sealed record CommitmentBreachRecord(
    string CommitmentId,
    string OrganizationId,
    string OperationId,
    DateTimeOffset DueAt,
    DateTimeOffset BreachedAt,
    string ReasonCode,
    string ConditionKey);

public sealed record CommitmentRiskItemRecord(
    CommitmentRecord Commitment,
    string OperationTypeKey,
    string RiskStatus,
    string ReasonCode,
    DateTimeOffset? EffectiveDueAt,
    DateTimeOffset? ReferenceAt,
    DateTimeOffset? BreachAt,
    DateTimeOffset? BreachedAt);

public sealed record AtRiskViewRecord(
    DateTimeOffset AsOf,
    string TimeZone,
    IReadOnlyList<CommitmentRiskItemRecord> Items);

public sealed record QueueBottleneckRecord(
    string QueueId,
    string Name,
    int OpenItems,
    int OverdueItems,
    int WaitingDecisions,
    long OldestOpenAgeSeconds,
    DateTimeOffset? OldestOpenCreatedAt);

public sealed record BottleneckViewRecord(
    DateTimeOffset AsOf,
    string TimeZone,
    DateTimeOffset UpcomingWindowEnd,
    long OldestOpenAgeSeconds,
    DateTimeOffset? OldestOpenCreatedAt,
    int OpenWorkItems,
    int OverdueWorkItems,
    int UpcomingDueWorkItems,
    int OverdueCommitments,
    int OpenDecisions,
    IReadOnlyList<QueueBottleneckRecord> Queues);

public sealed record CommitmentRiskEvaluationResult(
    int OrganizationsChecked,
    int BreachesRecorded,
    int AtRiskEventsRecorded);

public static partial class OperationsTimeZones
{
    public const string Default = "UTC";

    [GeneratedRegex("^[A-Za-z0-9_+.-]+(/[A-Za-z0-9_+.-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IanaShape();

    public static string RequireIana(string? value)
    {
        var zone = value?.Trim();
        if (string.IsNullOrEmpty(zone))
        {
            throw new OperationsValidationException(
                "timeZone is required and must be an IANA time zone name.");
        }

        if (zone.Length > 64
            || zone.Contains(' ', StringComparison.Ordinal)
            || !IanaShape().IsMatch(zone))
        {
            throw new OperationsValidationException(
                "timeZone must be a bounded IANA time zone name, not a Windows time zone id.");
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        catch (Exception exception) when (
            exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new OperationsValidationException(
                $"timeZone '{zone}' is not a known IANA time zone.");
        }

        return zone;
    }

    public static TimeZoneInfo Find(string zoneId)
    {
        var clean = RequireIana(zoneId);
        return TimeZoneInfo.FindSystemTimeZoneById(clean);
    }
}

public static class OperationsCalendarValidation
{
    public const int MaxWindowsPerDay = 16;
    public const int MaxWeeklyWindows = 64;
    public const int MaxDatedEntries = 100;
    public const int MaxClosures = 100;
    public const int MaxClosureDays = 3660;

    private static readonly string[] DayTokens =
        ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    public static string RequireName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name)
            || name.Length > 160
            || name.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name is required and must be at most 160 characters without control characters.");
        }

        return name;
    }

    public static string? NormalizeDescription(string? value)
    {
        var description = value?.Trim();
        if (string.IsNullOrEmpty(description))
        {
            return null;
        }

        if (description.Length > 1000 || description.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "description must be at most 1000 characters without control characters.");
        }

        return description;
    }

    public static string NormalizeTime(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)
            || text.Length != 5
            || text[2] != ':'
            || !int.TryParse(text.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(text.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
            || hour is < 0 or > 23
            || minute is < 0 or > 59)
        {
            throw new OperationsValidationException(
                $"{parameter} must use HH:mm in 24-hour time.");
        }

        return text;
    }

    public static int ToMinutes(string time, string parameter)
    {
        var clean = NormalizeTime(time, parameter);
        return (int.Parse(clean[..2], CultureInfo.InvariantCulture) * 60)
            + int.Parse(clean[3..], CultureInfo.InvariantCulture);
    }

    public static string NormalizeDate(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)
            || !DateOnly.TryParseExact(
                text,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            throw new OperationsValidationException(
                $"{parameter} must use yyyy-MM-dd.");
        }

        return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string? OptionalReasonCode(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!OperationsDefinitionValidator.IsSafeToken(text, 64))
        {
            throw new OperationsValidationException(
                "reasonCode must be a safe identifier.");
        }

        return text;
    }

    public static IReadOnlyList<OperationsCalendarTimeWindow> NormalizeWindows(
        IReadOnlyList<OperationsCalendarTimeWindow>? windows,
        string parameter)
    {
        var source = windows ?? [];
        if (source.Count > MaxWindowsPerDay)
        {
            throw new OperationsValidationException(
                $"{parameter} must contain at most {MaxWindowsPerDay} windows.");
        }

        var normalized = new List<(int Start, int End, string StartText, string EndText)>();
        foreach (var window in source)
        {
            if (window is null)
            {
                throw new OperationsValidationException(
                    $"{parameter} cannot contain null windows.");
            }

            var start = ToMinutes(window.Start, $"{parameter}.start");
            var end = ToMinutes(window.End, $"{parameter}.end");
            if (end <= start)
            {
                throw new OperationsValidationException(
                    $"{parameter} end must be later than start on the same local day.");
            }

            normalized.Add((start, end, window.Start.Trim(), window.End.Trim()));
        }

        normalized.Sort((left, right) => left.Start.CompareTo(right.Start));
        for (var index = 1; index < normalized.Count; index++)
        {
            if (normalized[index].Start < normalized[index - 1].End)
            {
                throw new OperationsValidationException(
                    $"{parameter} windows must not overlap.");
            }
        }

        return normalized
            .Select(item => new OperationsCalendarTimeWindow(item.StartText, item.EndText))
            .ToArray();
    }

    public static IReadOnlyList<OperationsCalendarWeeklyWindow> NormalizeWeeklyWindows(
        IReadOnlyList<OperationsCalendarWeeklyWindow>? windows)
    {
        var source = windows ?? [];
        if (source.Count > MaxWeeklyWindows)
        {
            throw new OperationsValidationException(
                $"weeklyWindows must contain at most {MaxWeeklyWindows} windows.");
        }

        var normalized = new List<(string Day, int Start, int End, string StartText, string EndText)>();
        foreach (var window in source)
        {
            if (window is null)
            {
                throw new OperationsValidationException(
                    "weeklyWindows cannot contain null windows.");
            }

            var day = window.DayOfWeek?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!DayTokens.Contains(day, StringComparer.Ordinal))
            {
                throw new OperationsValidationException(
                    "weeklyWindows.dayOfWeek must be mon, tue, wed, thu, fri, sat or sun.");
            }

            var start = ToMinutes(window.Start, "weeklyWindows.start");
            var end = ToMinutes(window.End, "weeklyWindows.end");
            if (end <= start)
            {
                throw new OperationsValidationException(
                    "weeklyWindows end must be later than start on the same local day.");
            }

            normalized.Add((day, start, end, window.Start.Trim(), window.End.Trim()));
        }

        normalized.Sort((left, right) =>
        {
            var day = Array.IndexOf(DayTokens, left.Day)
                .CompareTo(Array.IndexOf(DayTokens, right.Day));
            return day != 0 ? day : left.Start.CompareTo(right.Start);
        });
        for (var index = 1; index < normalized.Count; index++)
        {
            if (normalized[index].Day == normalized[index - 1].Day
                && normalized[index].Start < normalized[index - 1].End)
            {
                throw new OperationsValidationException(
                    "weeklyWindows must not overlap on the same day.");
            }
        }

        return normalized
            .Select(item => new OperationsCalendarWeeklyWindow(
                item.Day,
                item.StartText,
                item.EndText))
            .ToArray();
    }

    public static IReadOnlyList<OperationsCalendarDateOverride> NormalizeDateOverrides(
        IReadOnlyList<OperationsCalendarDateOverride>? overrides)
    {
        var source = overrides ?? [];
        if (source.Count > MaxDatedEntries)
        {
            throw new OperationsValidationException(
                $"dateOverrides must contain at most {MaxDatedEntries} entries.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<OperationsCalendarDateOverride>();
        foreach (var item in source)
        {
            if (item is null)
            {
                throw new OperationsValidationException(
                    "dateOverrides cannot contain null entries.");
            }

            var date = NormalizeDate(item.Date, "dateOverrides.date");
            if (!seen.Add(date))
            {
                throw new OperationsValidationException(
                    "dateOverrides must not repeat a date.");
            }

            normalized.Add(new OperationsCalendarDateOverride(
                date,
                NormalizeWindows(item.Windows, "dateOverrides.windows"),
                OptionalReasonCode(item.ReasonCode)));
        }

        return normalized
            .OrderBy(item => item.Date, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<OperationsCalendarDatedException> NormalizeDatedExceptions(
        IReadOnlyList<OperationsCalendarDatedException>? exceptions)
    {
        var source = exceptions ?? [];
        if (source.Count > MaxDatedEntries)
        {
            throw new OperationsValidationException(
                $"datedExceptions must contain at most {MaxDatedEntries} entries.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<OperationsCalendarDatedException>();
        foreach (var item in source)
        {
            if (item is null)
            {
                throw new OperationsValidationException(
                    "datedExceptions cannot contain null entries.");
            }

            var date = NormalizeDate(item.Date, "datedExceptions.date");
            if (!seen.Add(date))
            {
                throw new OperationsValidationException(
                    "datedExceptions must not repeat a date.");
            }

            var windows = NormalizeWindows(item.Windows, "datedExceptions.windows");
            if (windows.Count == 0)
            {
                throw new OperationsValidationException(
                    "datedExceptions must contain at least one window; use dateOverrides or closures to close a date.");
            }

            normalized.Add(new OperationsCalendarDatedException(
                date,
                windows,
                OptionalReasonCode(item.ReasonCode)));
        }

        return normalized
            .OrderBy(item => item.Date, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<OperationsCalendarClosure> NormalizeClosures(
        IReadOnlyList<OperationsCalendarClosure>? closures)
    {
        var source = closures ?? [];
        if (source.Count > MaxClosures)
        {
            throw new OperationsValidationException(
                $"closures must contain at most {MaxClosures} entries.");
        }

        var normalized = new List<OperationsCalendarClosure>();
        foreach (var item in source)
        {
            if (item is null)
            {
                throw new OperationsValidationException(
                    "closures cannot contain null entries.");
            }

            var start = ParseRequiredDate(item.StartDate, "closures.startDate");
            var end = ParseRequiredDate(item.EndDate, "closures.endDate");
            if (end < start)
            {
                throw new OperationsValidationException(
                    "closures.endDate must not be earlier than startDate.");
            }

            if (end.DayNumber - start.DayNumber > MaxClosureDays)
            {
                throw new OperationsValidationException(
                    $"closures must not span more than {MaxClosureDays} days.");
            }

            normalized.Add(new OperationsCalendarClosure(
                start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                OptionalReasonCode(item.ReasonCode)));
        }

        return normalized
            .OrderBy(item => item.StartDate, StringComparer.Ordinal)
            .ThenBy(item => item.EndDate, StringComparer.Ordinal)
            .ToArray();
    }

    public static DateOnly ParseRequiredDate(string? value, string parameter) =>
        DateOnly.ParseExact(
            NormalizeDate(value, parameter),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None);

    public static string DayToken(DateOnly date) =>
        date.DayOfWeek switch
        {
            DayOfWeek.Monday => "mon",
            DayOfWeek.Tuesday => "tue",
            DayOfWeek.Wednesday => "wed",
            DayOfWeek.Thursday => "thu",
            DayOfWeek.Friday => "fri",
            DayOfWeek.Saturday => "sat",
            _ => "sun",
        };

    public static bool IsClosedOn(OperationsCalendarRecord calendar, DateOnly date)
    {
        foreach (var closure in calendar.Closures)
        {
            var start = ParseRequiredDate(closure.StartDate, "closures.startDate");
            var end = ParseRequiredDate(closure.EndDate, "closures.endDate");
            if (date >= start && date <= end)
            {
                return true;
            }
        }

        return false;
    }
}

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
