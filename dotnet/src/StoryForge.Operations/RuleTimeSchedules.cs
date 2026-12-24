using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

/// <summary>
/// UTC schedule math for Phase 3 time triggers. A weekly schedule converts its
/// local time with the trigger's explicit IANA zone: a nonexistent local time
/// moves forward to the next valid instant and a repeated local time resolves
/// to its first occurrence. The server operating-system zone is never used.
/// </summary>
public static class RuleTimeSchedules
{
    public const int DefaultCatchUpLimit = 5;
    public const int DefaultRetryMaxAttempts = 3;
    public const int DefaultRetryBaseSeconds = 5;
    public const int MaxRetryBackoffSeconds = 300;

    public static string Canonical(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString(
            "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    public static bool IsRecurring(RuleTriggerDefinition definition) =>
        definition.IntervalSeconds is not null || definition.DaysOfWeek is not null;

    public static bool IsRelative(RuleTriggerDefinition definition) =>
        definition.Reference is not null;

    public static DateTimeOffset? InitialDue(
        RuleTriggerDefinition definition,
        DateTimeOffset now)
    {
        if (definition.FixedAt is not null)
        {
            return definition.FixedAt.Value.ToUniversalTime();
        }

        if (definition.IntervalSeconds is not null)
        {
            return now.ToUniversalTime().AddSeconds(definition.IntervalSeconds.Value);
        }

        if (definition.DaysOfWeek is not null)
        {
            return NextWeekly(now, definition, inclusive: true);
        }

        return null;
    }

    public static DateTimeOffset? NextRecurringSlot(
        RuleTriggerDefinition definition,
        DateTimeOffset slot)
    {
        if (definition.IntervalSeconds is not null)
        {
            return slot.ToUniversalTime().AddSeconds(definition.IntervalSeconds.Value);
        }

        if (definition.DaysOfWeek is not null)
        {
            return NextWeekly(slot, definition, inclusive: false);
        }

        return null;
    }

    public static DateTimeOffset NextWeekly(
        DateTimeOffset after,
        RuleTriggerDefinition definition,
        bool inclusive)
    {
        if (definition.DaysOfWeek is null
            || definition.DaysOfWeek.Count == 0
            || string.IsNullOrWhiteSpace(definition.LocalTime)
            || string.IsNullOrWhiteSpace(definition.TimeZone))
        {
            throw new OperationsValidationException("The weekly schedule is incomplete.");
        }

        var parts = definition.LocalTime.Split(':');
        var hour = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var minute = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(definition.TimeZone);
        var afterUtc = after.ToUniversalTime();
        var localDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(afterUtc.UtcDateTime, zone));
        for (var offset = 0; offset <= 14; offset++)
        {
            var date = localDate.AddDays(offset);
            if (!definition.DaysOfWeek.Contains(
                    WeekdayToken(date.DayOfWeek), StringComparer.Ordinal))
            {
                continue;
            }

            var candidate = ConvertLocalToUtc(
                zone, date.ToDateTime(new TimeOnly(hour, minute)));
            if (inclusive ? candidate >= afterUtc : candidate > afterUtc)
            {
                return candidate;
            }
        }

        throw new OperationsValidationException(
            "The weekly schedule could not resolve a next occurrence.");
    }

    public static DateTimeOffset ConvertLocalToUtc(TimeZoneInfo zone, DateTime local)
    {
        var adjusted = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(adjusted) && guard < 180)
        {
            adjusted = adjusted.AddMinutes(1);
            guard++;
        }

        var unspecified = DateTime.SpecifyKind(adjusted, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(unspecified))
        {
            var offsets = zone.GetAmbiguousTimeOffsets(unspecified);
            var first = offsets.Max();
            return new DateTimeOffset(
                DateTime.SpecifyKind(unspecified - first, DateTimeKind.Utc),
                TimeSpan.Zero);
        }

        var utc = zone.IsInvalidTime(unspecified)
            ? adjusted
            : TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
        return new DateTimeOffset(
            DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeSpan.Zero);
    }

    private static string WeekdayToken(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "mon",
        DayOfWeek.Tuesday => "tue",
        DayOfWeek.Wednesday => "wed",
        DayOfWeek.Thursday => "thu",
        DayOfWeek.Friday => "fri",
        DayOfWeek.Saturday => "sat",
        _ => "sun",
    };
}
