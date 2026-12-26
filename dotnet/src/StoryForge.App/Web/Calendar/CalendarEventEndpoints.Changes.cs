using Microsoft.AspNetCore.Http;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal static partial class CalendarEventEndpoints
{
    private static IResult OccurrenceNotFound(HttpContext context) =>
        CalendarProblems.Create(
            context,
            StatusCodes.Status404NotFound,
            "calendar.occurrence.not_found",
            "Occurrence not found",
            "The occurrence was not found in this event series.");

    private static List<string> SeriesChangedFields(
        CalendarEventRecord current,
        CalendarEventRecord updated)
    {
        var fields = new List<string>();
        if (!string.Equals(current.Title, updated.Title, StringComparison.Ordinal))
        {
            fields.Add("title");
        }

        if (!string.Equals(current.Description, updated.Description, StringComparison.Ordinal))
        {
            fields.Add("description");
        }

        if (!string.Equals(current.Location, updated.Location, StringComparison.Ordinal))
        {
            fields.Add("location");
        }

        if (!string.Equals(current.MeetingUrl, updated.MeetingUrl, StringComparison.Ordinal))
        {
            fields.Add("meetingUrl");
        }

        AddTimeChanges(fields, current.Time, updated.Time);
        if (!string.Equals(current.TimeZone, updated.TimeZone, StringComparison.Ordinal))
        {
            fields.Add("timeZone");
        }

        if (!RecurrenceEquals(current.Recurrence, updated.Recurrence))
        {
            fields.Add("recurrence");
        }

        if (!RemindersEqual(current.Reminders, updated.Reminders))
        {
            fields.Add("reminders");
        }

        if (current.Visibility != updated.Visibility)
        {
            fields.Add("visibility");
        }

        if (!ParticipantsEqual(current.Participants, updated.Participants))
        {
            fields.Add("participants");
        }

        if (current.Status != updated.Status)
        {
            fields.Add("status");
        }

        return fields;
    }

    private static List<string> OccurrenceChangedFields(
        CalendarOccurrenceException? existing,
        CalendarOccurrenceException updated)
    {
        var fields = new List<string> { "occurrence" };
        if (!string.Equals(existing?.Title, updated.Title, StringComparison.Ordinal))
        {
            fields.Add("title");
        }

        if (!string.Equals(existing?.Description, updated.Description, StringComparison.Ordinal))
        {
            fields.Add("description");
        }

        if (!string.Equals(existing?.Location, updated.Location, StringComparison.Ordinal))
        {
            fields.Add("location");
        }

        if (!string.Equals(existing?.MeetingUrl, updated.MeetingUrl, StringComparison.Ordinal))
        {
            fields.Add("meetingUrl");
        }

        AddTimeChanges(fields, existing?.ReplacementTime, updated.ReplacementTime);
        if (existing?.Reminders is null && updated.Reminders is null)
        {
            return fields;
        }

        if (!RemindersEqual(existing?.Reminders ?? [], updated.Reminders ?? []))
        {
            fields.Add("reminders");
        }

        return fields;
    }

    private static void AddTimeChanges(
        List<string> fields,
        CalendarEventTime? before,
        CalendarEventTime? after)
    {
        if (before is null && after is null)
        {
            return;
        }

        if (before is null && after is not null)
        {
            fields.Add("allDay");
            if (after is CalendarEventTime.Timed)
            {
                fields.Add("startAt");
                fields.Add("endAt");
            }
            else
            {
                fields.Add("startDate");
                fields.Add("endDateExclusive");
            }

            return;
        }

        if (before is not null && after is null)
        {
            return;
        }

        if (before!.IsAllDay != after!.IsAllDay)
        {
            fields.Add("allDay");
            return;
        }

        if (before is CalendarEventTime.Timed beforeTimed
            && after is CalendarEventTime.Timed afterTimed)
        {
            if (beforeTimed.StartAt != afterTimed.StartAt)
            {
                fields.Add("startAt");
            }

            if (beforeTimed.EndAt != afterTimed.EndAt)
            {
                fields.Add("endAt");
            }
        }
        else if (before is CalendarEventTime.AllDay beforeAllDay
                 && after is CalendarEventTime.AllDay afterAllDay)
        {
            if (beforeAllDay.StartDate != afterAllDay.StartDate)
            {
                fields.Add("startDate");
            }

            if (beforeAllDay.EndDateExclusive != afterAllDay.EndDateExclusive)
            {
                fields.Add("endDateExclusive");
            }
        }
    }

    private static bool RecurrenceEquals(
        CalendarRecurrenceRule? left,
        CalendarRecurrenceRule? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left.Frequency != right.Frequency
            || left.Interval != right.Interval
            || left.Count != right.Count
            || !left.ByDay.SequenceEqual(right.ByDay))
        {
            return false;
        }

        return (left.Until, right.Until) switch
        {
            (null, null) => true,
            (CalendarRecurrenceUntil.LocalDate a, CalendarRecurrenceUntil.LocalDate b) =>
                a.Date == b.Date,
            (CalendarRecurrenceUntil.UtcInstant a, CalendarRecurrenceUntil.UtcInstant b) =>
                a.Utc.ToUniversalTime() == b.Utc.ToUniversalTime(),
            _ => false,
        };
    }

    private static bool RemindersEqual(
        IReadOnlyList<CalendarReminder> left,
        IReadOnlyList<CalendarReminder> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (left[index].MinutesBeforeStart != right[index].MinutesBeforeStart)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ParticipantsEqual(
        IReadOnlyList<CalendarParticipant> left,
        IReadOnlyList<CalendarParticipant> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var leftSorted = left.OrderBy(item => item.UserId, StringComparer.Ordinal).ToArray();
        var rightSorted = right.OrderBy(item => item.UserId, StringComparer.Ordinal).ToArray();
        for (var index = 0; index < leftSorted.Length; index++)
        {
            if (!string.Equals(
                    leftSorted[index].UserId,
                    rightSorted[index].UserId,
                    StringComparison.Ordinal)
                || leftSorted[index].Role != rightSorted[index].Role
                || leftSorted[index].Response != rightSorted[index].Response)
            {
                return false;
            }
        }

        return true;
    }
}
