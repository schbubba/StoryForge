using System.Globalization;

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
