using System.Globalization;

namespace StoryForge.Calendar;

/// <summary>
/// Closed parser for the first-release recurrence grammar. The parser accepts
/// only FREQ, INTERVAL, BYDAY, COUNT and UNTIL with DAILY or WEEKLY rules. It
/// rejects monthly/yearly/hourly rules and arbitrary RRULE text.
/// </summary>
public static class CalendarRecurrenceParser
{
    public static CalendarRecurrenceRule Parse(string? rruleText)
    {
        var text = rruleText?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw Invalid("Recurrence rule text is required.");
        }

        if (text.Length > CalendarLimits.MaxRecurrenceTextLength)
        {
            throw Invalid(
                $"Recurrence rule text must be at most {CalendarLimits.MaxRecurrenceTextLength} characters.");
        }

        CalendarRecurrenceFrequency? frequency = null;
        int? interval = null;
        IReadOnlyList<DayOfWeek>? byDay = null;
        int? count = null;
        CalendarRecurrenceUntil? until = null;
        foreach (var part in text.Split(';'))
        {
            if (part.Length == 0 || part.Any(char.IsWhiteSpace))
            {
                throw Invalid("Recurrence rule contains an empty or malformed part.");
            }

            var separator = part.IndexOf('=');
            if (separator <= 0 || separator != part.LastIndexOf('=') || separator == part.Length - 1)
            {
                throw Invalid("Recurrence rule parts must use NAME=VALUE.");
            }

            var name = part[..separator].ToUpperInvariant();
            var value = part[(separator + 1)..].ToUpperInvariant();
            switch (name)
            {
                case "FREQ":
                    if (frequency is not null)
                    {
                        throw Invalid("Recurrence rule repeats FREQ.");
                    }

                    frequency = value switch
                    {
                        "DAILY" => CalendarRecurrenceFrequency.Daily,
                        "WEEKLY" => CalendarRecurrenceFrequency.Weekly,
                        _ => throw Invalid(
                            $"Recurrence frequency '{value}' is not supported; use DAILY or WEEKLY."),
                    };
                    break;
                case "INTERVAL":
                    if (interval is not null)
                    {
                        throw Invalid("Recurrence rule repeats INTERVAL.");
                    }

                    if (!int.TryParse(
                            value,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out var parsedInterval))
                    {
                        throw Invalid("Recurrence INTERVAL must be an integer.");
                    }

                    interval = parsedInterval;
                    break;
                case "BYDAY":
                    if (byDay is not null)
                    {
                        throw Invalid("Recurrence rule repeats BYDAY.");
                    }

                    byDay = ParseByDay(value);
                    break;
                case "COUNT":
                    if (count is not null)
                    {
                        throw Invalid("Recurrence rule repeats COUNT.");
                    }

                    if (!int.TryParse(
                            value,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out var parsedCount))
                    {
                        throw Invalid("Recurrence COUNT must be an integer.");
                    }

                    count = parsedCount;
                    break;
                case "UNTIL":
                    if (until is not null)
                    {
                        throw Invalid("Recurrence rule repeats UNTIL.");
                    }

                    until = ParseUntil(value);
                    break;
                default:
                    throw Invalid($"Recurrence rule field '{name}' is not supported.");
            }
        }

        if (frequency is null)
        {
            throw Invalid("Recurrence rule requires FREQ.");
        }

        var rule = new CalendarRecurrenceRule(
            frequency.Value,
            interval ?? 1,
            byDay ?? [],
            count,
            until);
        try
        {
            return CalendarRecurrenceValidation.NormalizeSyntax(rule);
        }
        catch (CalendarValidationException exception)
        {
            throw Invalid(exception.Message);
        }
    }

    private static IReadOnlyList<DayOfWeek> ParseByDay(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw Invalid("Recurrence BYDAY must not be empty.");
        }

        var days = new List<DayOfWeek>();
        foreach (var token in value.Split(','))
        {
            if (!CalendarSchedule.TryParseWeekdayToken(token, out var day))
            {
                throw Invalid($"Recurrence BYDAY token '{token}' is not supported.");
            }

            days.Add(day);
        }

        return days;
    }

    private static CalendarRecurrenceUntil ParseUntil(string value)
    {
        if (value.Length == 8
            && DateOnly.TryParseExact(
                value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            return new CalendarRecurrenceUntil.LocalDate(date);
        }

        if (value.Length == 16
            && DateTimeOffset.TryParseExact(
                value,
                "yyyyMMdd'T'HHmmss'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var instant))
        {
            return new CalendarRecurrenceUntil.UtcInstant(instant.ToUniversalTime());
        }

        throw Invalid("Recurrence UNTIL must use yyyyMMdd or yyyyMMddTHHmmssZ.");
    }

    private static CalendarValidationException Invalid(string message) => new(message);
}
