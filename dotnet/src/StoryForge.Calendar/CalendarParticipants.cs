namespace StoryForge.Calendar;

internal static class CalendarParticipants
{
    public static IReadOnlyList<CalendarParticipant> ValidateParticipants(
        IReadOnlyList<CalendarParticipant>? participants,
        CalendarScope scope,
        string organizerUserId)
    {
        var source = participants ?? [];
        if (scope == CalendarScope.Personal && source.Count > 0)
        {
            throw Invalid("Personal calendar events must not include participants.");
        }

        if (source.Count > CalendarLimits.MaxParticipants)
        {
            throw Invalid(
                $"participants must contain at most {CalendarLimits.MaxParticipants} entries.");
        }

        var userIds = new HashSet<string>(StringComparer.Ordinal);
        var organizerCount = 0;
        var normalized = new List<CalendarParticipant>(source.Count);
        foreach (var participant in source)
        {
            if (participant is null)
            {
                throw Invalid("participants must not contain null entries.");
            }

            var userId = CalendarText.RequireId(participant.UserId, "participant.userId");
            if (!userIds.Add(userId))
            {
                throw Invalid("participants must contain unique user ids.");
            }

            if (!Enum.IsDefined(participant.Role))
            {
                throw Invalid("participant role must be organizer or attendee.");
            }

            if (!Enum.IsDefined(participant.Response))
            {
                throw Invalid("participant response is not supported.");
            }

            if (participant.Role == CalendarParticipantRole.Organizer)
            {
                organizerCount++;
                if (organizerCount > 1
                    || !string.Equals(userId, organizerUserId, StringComparison.Ordinal))
                {
                    throw Invalid(
                        "The organizer participant role must belong to the event organizer at most once.");
                }
            }

            normalized.Add(new CalendarParticipant(userId, participant.Role, participant.Response));
        }

        return normalized
            .OrderBy(item => item.UserId, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<CalendarReminder> NormalizeReminders(
        IReadOnlyList<CalendarReminder>? reminders)
    {
        var source = reminders ?? [];
        if (source.Count > CalendarLimits.MaxReminders)
        {
            throw Invalid($"reminders must contain at most {CalendarLimits.MaxReminders} entries.");
        }

        var offsets = new HashSet<int>();
        var normalized = new List<CalendarReminder>(source.Count);
        foreach (var reminder in source)
        {
            if (reminder is null)
            {
                throw Invalid("reminders must not contain null entries.");
            }

            var minutes = ValidateReminderOffset(reminder);
            if (!offsets.Add(minutes))
            {
                throw Invalid("reminders must not contain duplicate offsets.");
            }

            normalized.Add(new CalendarReminder(minutes));
        }

        normalized.Sort((left, right) => left.MinutesBeforeStart.CompareTo(right.MinutesBeforeStart));
        return normalized;
    }

    public static int ValidateReminderOffset(CalendarReminder reminder)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        if (reminder.MinutesBeforeStart < CalendarLimits.MinReminderMinutesBeforeStart
            || reminder.MinutesBeforeStart > CalendarLimits.MaxReminderMinutesBeforeStart)
        {
            throw Invalid(
                $"reminders must be between {CalendarLimits.MinReminderMinutesBeforeStart} and {CalendarLimits.MaxReminderMinutesBeforeStart} minutes before start.");
        }

        return reminder.MinutesBeforeStart;
    }

    private static CalendarValidationException Invalid(string message) => new(message);
}
