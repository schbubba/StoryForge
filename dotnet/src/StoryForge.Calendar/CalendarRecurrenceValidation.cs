namespace StoryForge.Calendar;

internal static class CalendarRecurrenceValidation
{
    public static CalendarRecurrenceRule? Validate(
        CalendarRecurrenceRule? rule,
        CalendarEventTime time)
    {
        if (rule is null)
        {
            return null;
        }

        var normalized = NormalizeSyntax(rule);
        CalendarRecurrenceUntil? until = null;
        if (normalized.Until is not null)
        {
            if (time is CalendarEventTime.AllDay allDay)
            {
                if (normalized.Until is not CalendarRecurrenceUntil.LocalDate localDate)
                {
                    throw Invalid("All-day recurrence until must be a local date.");
                }

                var firstDate = allDay.StartDate;
                if (localDate.Date < firstDate)
                {
                    throw Invalid("recurrence until must not be earlier than the first occurrence.");
                }

                if (localDate.Date > firstDate.AddYears(CalendarLimits.MaxRecurrenceUntilYears))
                {
                    throw Invalid(
                        $"recurrence until must be within {CalendarLimits.MaxRecurrenceUntilYears} years of the series start.");
                }

                until = new CalendarRecurrenceUntil.LocalDate(localDate.Date);
            }
            else
            {
                if (normalized.Until is not CalendarRecurrenceUntil.UtcInstant instant)
                {
                    throw Invalid("Timed recurrence until must be a UTC instant.");
                }

                var startAt = ((CalendarEventTime.Timed)time).StartAt;
                var untilUtc = instant.Utc.ToUniversalTime();
                if (untilUtc < startAt)
                {
                    throw Invalid("recurrence until must not be earlier than the first occurrence.");
                }

                if (untilUtc > startAt.AddYears(CalendarLimits.MaxRecurrenceUntilYears))
                {
                    throw Invalid(
                        $"recurrence until must be within {CalendarLimits.MaxRecurrenceUntilYears} years of the series start.");
                }

                until = new CalendarRecurrenceUntil.UtcInstant(untilUtc);
            }
        }

        return normalized with { Until = until };
    }

    public static CalendarRecurrenceRule NormalizeSyntax(CalendarRecurrenceRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!Enum.IsDefined(rule.Frequency))
        {
            throw Invalid("recurrence frequency must be daily or weekly.");
        }

        if (rule.Interval < CalendarLimits.MinRecurrenceInterval
            || rule.Interval > CalendarLimits.MaxRecurrenceInterval)
        {
            throw Invalid(
                $"recurrence interval must be between {CalendarLimits.MinRecurrenceInterval} and {CalendarLimits.MaxRecurrenceInterval}.");
        }

        var sourceDays = rule.ByDay ?? [];
        if (rule.Frequency == CalendarRecurrenceFrequency.Daily && sourceDays.Count > 0)
        {
            throw Invalid("Daily recurrence must not specify byDay.");
        }

        var days = new HashSet<DayOfWeek>();
        foreach (var day in sourceDays)
        {
            if (!Enum.IsDefined(day) || !days.Add(day))
            {
                throw Invalid("recurrence byDay must contain unique weekday values.");
            }
        }

        var normalizedDays = days
            .OrderBy(CalendarSchedule.WeekdayMondayIndex)
            .ToArray();
        if (rule.Count is { } count
            && (count < CalendarLimits.MinRecurrenceCount
                || count > CalendarLimits.MaxRecurrenceCount))
        {
            throw Invalid(
                $"recurrence count must be between {CalendarLimits.MinRecurrenceCount} and {CalendarLimits.MaxRecurrenceCount}.");
        }

        if (rule.Count is not null && rule.Until is not null)
        {
            throw Invalid("recurrence must set only one of count or until.");
        }

        return new CalendarRecurrenceRule(
            rule.Frequency,
            rule.Interval,
            normalizedDays,
            rule.Count,
            rule.Until);
    }

    private static CalendarValidationException Invalid(string message) => new(message);
}
