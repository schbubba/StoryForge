using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed record CalendarEventRangeResult(
    IReadOnlyList<CalendarEventRecord> Events,
    bool Truncated);

public sealed partial class CalendarStore
{
    /// <summary>
    /// Bounded candidate query for the unified calendar entries projection.
    /// It reads only events in the supplied calendars that can overlap the
    /// requested window (including recurring series that started before the
    /// window) and never loads unrelated history. Recurrence expansion happens
    /// in the pure expander on the returned candidates.
    /// </summary>
    public CalendarEventRangeResult QueryEventsForRange(
        string organizationId,
        IReadOnlyList<string> calendarIds,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        bool includeCancelled = false,
        int limit = 2000)
    {
        organizationId = RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(calendarIds);
        var fromUtc = fromInclusive.ToUniversalTime();
        var toUtc = toExclusive.ToUniversalTime();
        if (toUtc <= fromUtc)
        {
            throw Invalid("The query window end must be after the start.");
        }

        var bounded = Math.Clamp(limit, 1, 5000);
        var calendars = calendarIds
            .Select(id => CalendarValidation.RequireId(id, "calendarId"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (calendars.Length == 0)
        {
            return new CalendarEventRangeResult([], false);
        }

        // All-day dates are local to the event zone. A two-day pad around the
        // UTC window is enough for every IANA offset and DST boundary.
        var fromDate = fromUtc.AddDays(-2).UtcDateTime.ToString("yyyy-MM-dd");
        var toDate = toUtc.AddDays(2).UtcDateTime.ToString("yyyy-MM-dd");
        lock (_gate)
        {
            using var connection = Open();
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var truncated = false;
            foreach (var calendarId in calendars)
            {
                if (ids.Count > bounded)
                {
                    truncated = true;
                    break;
                }

                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT event_id
                    FROM (
                        SELECT event_id, start_at AS sort_key
                        FROM platform_events
                        WHERE organization_id = $organization
                          AND calendar_id = $calendar
                          AND all_day = 0
                          AND recurrence_frequency IS NULL
                          AND ($include_cancelled = 1 OR status <> 'cancelled')
                          AND start_at < $to AND end_at > $from
                        UNION ALL
                        SELECT event_id, start_at AS sort_key
                        FROM platform_events
                        WHERE organization_id = $organization
                          AND calendar_id = $calendar
                          AND all_day = 0
                          AND recurrence_frequency IS NOT NULL
                          AND ($include_cancelled = 1 OR status <> 'cancelled')
                          AND start_at < $to
                        UNION ALL
                        SELECT event_id, start_date AS sort_key
                        FROM platform_events
                        WHERE organization_id = $organization
                          AND calendar_id = $calendar
                          AND all_day = 1
                          AND recurrence_frequency IS NULL
                          AND ($include_cancelled = 1 OR status <> 'cancelled')
                          AND start_date < $to_date
                          AND end_date_exclusive > $from_date
                        UNION ALL
                        SELECT event_id, start_date AS sort_key
                        FROM platform_events
                        WHERE organization_id = $organization
                          AND calendar_id = $calendar
                          AND all_day = 1
                          AND recurrence_frequency IS NOT NULL
                          AND ($include_cancelled = 1 OR status <> 'cancelled')
                          AND start_date < $to_date
                    )
                    ORDER BY sort_key, event_id
                    LIMIT $remaining;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$calendar", calendarId);
                Add(command, "$from", Timestamp(fromUtc));
                Add(command, "$to", Timestamp(toUtc));
                Add(command, "$from_date", fromDate);
                Add(command, "$to_date", toDate);
                Add(command, "$include_cancelled", includeCancelled ? 1 : 0);
                Add(command, "$remaining", bounded - ids.Count + 1);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var eventId = reader.GetString(0);
                    if (seen.Add(eventId))
                    {
                        if (ids.Count >= bounded)
                        {
                            truncated = true;
                            break;
                        }

                        ids.Add(eventId);
                    }
                }

                if (truncated)
                {
                    break;
                }
            }

            var events = new List<CalendarEventRecord>(ids.Count);
            foreach (var eventId in ids)
            {
                var record = ReadEvent(
                    connection,
                    null,
                    organizationId,
                    eventId,
                    includeCancelled);
                if (record is not null)
                {
                    events.Add(record);
                }
            }

            return new CalendarEventRangeResult(events, truncated);
        }
    }
}
