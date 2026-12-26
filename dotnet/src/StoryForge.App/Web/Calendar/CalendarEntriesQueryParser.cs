using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Web.Calendar;

internal static partial class CalendarEntriesQueryParser
{
    private static readonly IReadOnlySet<string> AllowedParameters =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "from", "to", "timeZone", "sources", "calendarIds", "projectId",
            "operationId", "resourceId", "includeCancelled", "asOf", "limit",
            "cursor",
        };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdPattern();

    public static CalendarEntriesRequest Parse(IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(query);
        foreach (var key in query.Keys)
        {
            if (!AllowedParameters.Contains(key))
            {
                throw CalendarRequestException.Validation(
                    "query",
                    $"Unknown query parameter '{key}'.");
            }

            if (query[key].Count != 1)
            {
                throw CalendarRequestException.Validation(
                    key,
                    $"Query parameter '{key}' must be supplied once.");
            }
        }

        var from = RequireInstant(query, "from");
        var to = RequireInstant(query, "to");
        if (to <= from)
        {
            throw CalendarRequestException.Validation(
                "to",
                "to must be later than from.");
        }

        var maxSpan = TimeSpan.FromDays(CalendarEntryLimits.MaxRangeDays);
        if (to - from > maxSpan)
        {
            throw CalendarRequestException.Validation(
                "to",
                $"The query range must be at most {CalendarEntryLimits.MaxRangeDays} days.");
        }

        var timeZone = OptionalText(query, "timeZone");
        if (timeZone is not null && timeZone.Length > 64)
        {
            throw CalendarRequestException.Validation(
                "timeZone",
                "timeZone must be a bounded IANA time zone name.");
        }

        var sources = ParseSources(query);
        var calendarIds = ParseCalendarIds(query);
        var projectId = OptionalSafeId(query, "projectId");
        var operationId = OptionalSafeId(query, "operationId");
        var resourceId = OptionalSafeId(query, "resourceId");
        var includeCancelled = OptionalBoolean(query, "includeCancelled");
        var asOf = OptionalInstant(query, "asOf");
        var limit = ParseLimit(query);
        var cursor = OptionalText(query, "cursor");
        if (cursor is not null
            && cursor.Length > CalendarEntryLimits.MaxCursorLength)
        {
            throw CalendarRequestException.Validation(
                "cursor",
                "cursor is not a valid server cursor.");
        }

        return new CalendarEntriesRequest(
            from,
            to,
            timeZone,
            sources,
            calendarIds,
            projectId,
            operationId,
            resourceId,
            includeCancelled,
            asOf,
            limit,
            cursor);
    }

    private static IReadOnlyList<string> ParseSources(IQueryCollection query)
    {
        var raw = OptionalText(query, "sources");
        if (raw is null)
        {
            return CalendarEntryTypes.All;
        }

        var values = ParseCommaList(raw, "sources");
        if (values.Count == 0)
        {
            throw CalendarRequestException.Validation(
                "sources",
                "sources must list at least one known source.");
        }

        foreach (var value in values)
        {
            if (!CalendarEntryTypes.IsValid(value))
            {
                throw CalendarRequestException.Validation(
                    "sources",
                    "sources contains an unknown source value.");
            }
        }

        return CalendarEntryTypes.All
            .Where(source => values.Contains(source, StringComparer.Ordinal))
            .ToArray();
    }

    private static IReadOnlyList<string> ParseCalendarIds(IQueryCollection query)
    {
        var raw = OptionalText(query, "calendarIds");
        if (raw is null)
        {
            return [];
        }

        var values = ParseCommaList(raw, "calendarIds");
        if (values.Count == 0)
        {
            throw CalendarRequestException.Validation(
                "calendarIds",
                "calendarIds must list at least one calendar id.");
        }

        foreach (var value in values)
        {
            if (!IsSafeId(value))
            {
                throw CalendarRequestException.Validation(
                    "calendarIds",
                    "calendarIds contains an invalid calendar id.");
            }
        }

        return values.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static List<string> ParseCommaList(string raw, string field)
    {
        var values = new List<string>();
        foreach (var part in raw.Split(',', StringSplitOptions.None))
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0)
            {
                throw CalendarRequestException.Validation(
                    field,
                    $"{field} contains an empty value.");
            }

            values.Add(trimmed);
        }

        return values;
    }

    private static string? OptionalText(IQueryCollection query, string key)
    {
        if (!query.TryGetValue(key, out var values))
        {
            return null;
        }

        var text = values.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    private static DateTimeOffset RequireInstant(IQueryCollection query, string key)
    {
        var text = OptionalText(query, key);
        if (text is null)
        {
            throw CalendarRequestException.Validation(key, $"{key} is required.");
        }

        return ParseInstant(text, key);
    }

    private static DateTimeOffset? OptionalInstant(IQueryCollection query, string key)
    {
        var text = OptionalText(query, key);
        return text is null ? null : ParseInstant(text, key);
    }

    private static DateTimeOffset ParseInstant(string text, string field)
    {
        if (!text.Contains('T', StringComparison.Ordinal)
            || !DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces
                    | DateTimeStyles.AssumeUniversal
                    | DateTimeStyles.AdjustToUniversal,
                out var value))
        {
            throw CalendarRequestException.Validation(
                field,
                $"{field} must be an ISO 8601 UTC instant.");
        }

        return value.ToUniversalTime();
    }

    private static bool OptionalBoolean(IQueryCollection query, string key)
    {
        var text = OptionalText(query, key);
        if (text is null)
        {
            return false;
        }

        if (bool.TryParse(text, out var value))
        {
            return value;
        }

        throw CalendarRequestException.Validation(
            key,
            $"{key} must be true or false.");
    }

    private static int ParseLimit(IQueryCollection query)
    {
        var text = OptionalText(query, "limit");
        if (text is null)
        {
            return CalendarEntryLimits.DefaultPageLimit;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
            || limit < 1
            || limit > CalendarEntryLimits.MaxPageLimit)
        {
            throw CalendarRequestException.Validation(
                "limit",
                $"limit must be between 1 and {CalendarEntryLimits.MaxPageLimit}.");
        }

        return limit;
    }

    private static string? OptionalSafeId(IQueryCollection query, string key)
    {
        var text = OptionalText(query, key);
        if (text is null)
        {
            return null;
        }

        if (!IsSafeId(text))
        {
            throw CalendarRequestException.Validation(
                key,
                $"{key} must be a safe identifier.");
        }

        return text;
    }

    private static bool IsSafeId(string value) =>
        value.Length <= 128 && SafeIdPattern().IsMatch(value);
}
