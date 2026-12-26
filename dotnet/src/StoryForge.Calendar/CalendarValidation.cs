using StoryForge.Core.Time;

namespace StoryForge.Calendar;

/// <summary>
/// Bounded validation for native calendars and events. Control characters,
/// invalid Unicode, HTML tags, non-HTTPS meeting URLs, unsupported recurrence
/// fields and out-of-range values are rejected.
/// </summary>
public static class CalendarValidation
{
    public static string RequireId(string? value, string parameter) =>
        CalendarText.RequireId(value, parameter);

    public static CalendarRecord ValidateCalendar(CalendarRecord calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var calendarId = CalendarText.RequireId(calendar.CalendarId, "calendarId");
        var organizationId = CalendarText.RequireId(calendar.OrganizationId, "organizationId");
        if (!Enum.IsDefined(calendar.Scope))
        {
            throw Invalid("scope must be personal, organization or project.");
        }

        if (!Enum.IsDefined(calendar.Status))
        {
            throw Invalid("status must be active or archived.");
        }

        var ownerUserId = string.IsNullOrWhiteSpace(calendar.OwnerUserId)
            ? null
            : CalendarText.RequireId(calendar.OwnerUserId, "ownerUserId");
        var projectId = string.IsNullOrWhiteSpace(calendar.ProjectId)
            ? null
            : CalendarText.RequireId(calendar.ProjectId, "projectId");
        switch (calendar.Scope)
        {
            case CalendarScope.Personal:
                if (ownerUserId is null || projectId is not null)
                {
                    throw Invalid("A personal calendar requires ownerUserId and must not set projectId.");
                }

                break;
            case CalendarScope.Organization:
                if (ownerUserId is not null || projectId is not null)
                {
                    throw Invalid("An organization calendar must not set ownerUserId or projectId.");
                }

                break;
            case CalendarScope.Project:
                if (projectId is null || ownerUserId is not null)
                {
                    throw Invalid("A project calendar requires projectId and must not set ownerUserId.");
                }

                break;
        }

        var name = CalendarText.RequireSingleLineText(
            calendar.Name,
            "name",
            CalendarLimits.MaxCalendarNameLength);
        var description = CalendarText.OptionalPlainText(
            calendar.Description,
            "description",
            CalendarLimits.MaxCalendarDescriptionLength);
        var timeZone = RequireTimeZone(calendar.TimeZone);
        var createdAt = calendar.CreatedAt.ToUniversalTime();
        var updatedAt = calendar.UpdatedAt.ToUniversalTime();
        if (calendar.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarRecord(
            calendarId,
            organizationId,
            calendar.Scope,
            ownerUserId,
            projectId,
            name,
            description,
            timeZone,
            calendar.Status,
            calendar.Version,
            createdAt,
            updatedAt);
    }

    public static CalendarEventRecord ValidateEvent(
        CalendarEventRecord calendarEvent,
        CalendarRecord calendar) =>
        ValidateEventInternal(calendarEvent, calendar, writeTimeUtc: null);

    public static CalendarEventRecord ValidateEventForWrite(
        CalendarEventRecord calendarEvent,
        CalendarRecord calendar,
        DateTimeOffset writeTime) =>
        ValidateEventInternal(calendarEvent, calendar, writeTime.ToUniversalTime());

    private static CalendarEventRecord ValidateEventInternal(
        CalendarEventRecord calendarEvent,
        CalendarRecord calendar,
        DateTimeOffset? writeTimeUtc)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var normalizedCalendar = ValidateCalendar(calendar);
        var eventId = CalendarText.RequireId(calendarEvent.EventId, "eventId");
        var calendarId = CalendarText.RequireId(calendarEvent.CalendarId, "calendarId");
        var organizationId = CalendarText.RequireId(calendarEvent.OrganizationId, "organizationId");
        if (!string.Equals(calendarId, normalizedCalendar.CalendarId, StringComparison.Ordinal))
        {
            throw Invalid("calendarId must match the event calendar.");
        }

        if (!string.Equals(organizationId, normalizedCalendar.OrganizationId, StringComparison.Ordinal))
        {
            throw Invalid("organizationId must match the event calendar organization.");
        }

        var organizerUserId = CalendarText.RequireId(calendarEvent.OrganizerUserId, "organizerUserId");
        var title = CalendarText.RequireSingleLineText(
            calendarEvent.Title,
            "title",
            CalendarLimits.MaxTitleLength);
        var description = CalendarText.OptionalPlainText(
            calendarEvent.Description,
            "description",
            CalendarLimits.MaxDescriptionLength);
        var location = CalendarText.OptionalPlainText(
            calendarEvent.Location,
            "location",
            CalendarLimits.MaxLocationLength);
        var meetingUrl = CalendarText.OptionalMeetingUrl(calendarEvent.MeetingUrl);
        if (!Enum.IsDefined(calendarEvent.Visibility))
        {
            throw Invalid("visibility must be default or private.");
        }

        if (!Enum.IsDefined(calendarEvent.Status))
        {
            throw Invalid("status must be tentative, confirmed or cancelled.");
        }

        var timeZone = RequireTimeZone(calendarEvent.TimeZone);
        var zone = PlatformTimeZones.Find(timeZone);
        if (calendarEvent.Time is null)
        {
            throw Invalid("time is required.");
        }

        var time = CalendarTiming.ValidateForWrite(
            calendarEvent.Time,
            "time",
            timeZone,
            zone,
            writeTimeUtc);
        var recurrence = CalendarRecurrenceValidation.Validate(calendarEvent.Recurrence, time);
        var exceptions = ValidateExceptions(
            calendarEvent,
            eventId,
            time,
            timeZone,
            zone,
            recurrence,
            writeTimeUtc);
        var participants = CalendarParticipants.ValidateParticipants(
            calendarEvent.Participants,
            normalizedCalendar.Scope,
            organizerUserId);
        var reminders = CalendarParticipants.NormalizeReminders(calendarEvent.Reminders);
        if (calendarEvent.Sequence < 0)
        {
            throw Invalid("sequence must not be negative.");
        }

        if (calendarEvent.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = calendarEvent.CreatedAt.ToUniversalTime();
        var updatedAt = calendarEvent.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        DateTimeOffset? cancelledAt = calendarEvent.CancelledAt?.ToUniversalTime();
        if (calendarEvent.Status == CalendarEventStatus.Cancelled)
        {
            if (cancelledAt is null)
            {
                throw Invalid("A cancelled event requires cancelledAt.");
            }
        }
        else if (cancelledAt is not null)
        {
            throw Invalid("cancelledAt is only allowed when status is cancelled.");
        }

        return new CalendarEventRecord(
            eventId,
            calendarId,
            organizationId,
            organizerUserId,
            title,
            description,
            location,
            meetingUrl,
            calendarEvent.Visibility,
            calendarEvent.Status,
            time,
            timeZone,
            recurrence,
            exceptions,
            participants,
            reminders,
            calendarEvent.Sequence,
            calendarEvent.Version,
            createdAt,
            updatedAt,
            cancelledAt);
    }

    private static IReadOnlyList<CalendarOccurrenceException> ValidateExceptions(
        CalendarEventRecord calendarEvent,
        string eventId,
        CalendarEventTime time,
        string timeZone,
        TimeZoneInfo zone,
        CalendarRecurrenceRule? recurrence,
        DateTimeOffset? writeTimeUtc)
    {
        var source = calendarEvent.Exceptions ?? [];
        if (source.Count == 0)
        {
            return [];
        }

        if (recurrence is null)
        {
            throw Invalid("A single event cannot have occurrence exceptions.");
        }

        if (source.Count > CalendarLimits.MaxOccurrenceExceptions)
        {
            throw Invalid(
                $"exceptions must contain at most {CalendarLimits.MaxOccurrenceExceptions} entries.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<CalendarOccurrenceException>(source.Count);
        foreach (var exception in source)
        {
            if (exception is null)
            {
                throw Invalid("exceptions must not contain null entries.");
            }

            if (!string.Equals(exception.EventId, eventId, StringComparison.Ordinal))
            {
                throw Invalid("Occurrence exception eventId must match the event.");
            }

            if (!Enum.IsDefined(exception.Action))
            {
                throw Invalid("Occurrence exception action must be modified or cancelled.");
            }

            var key = exception.OccurrenceKey?.Trim();
            if (string.IsNullOrEmpty(key)
                || !CalendarSchedule.IsOccurrenceKeyInSeries(
                    recurrence,
                    time,
                    zone,
                    key))
            {
                throw Invalid("occurrenceKey must identify an occurrence of this series.");
            }

            if (!keys.Add(key))
            {
                throw Invalid("exceptions must not contain duplicate occurrenceKey values.");
            }

            if (exception.Action == CalendarOccurrenceExceptionAction.Cancelled)
            {
                if (exception.ReplacementTime is not null
                    || exception.Title is not null
                    || exception.Description is not null
                    || exception.Location is not null
                    || exception.MeetingUrl is not null
                    || exception.Reminders is not null)
                {
                    throw Invalid("A cancelled occurrence must not include replacement fields.");
                }

                normalized.Add(new CalendarOccurrenceException(eventId, key, exception.Action));
                continue;
            }

            if (exception.ReplacementTime is null)
            {
                throw Invalid("A modified occurrence requires replacementTime.");
            }

            var replacementTime = CalendarTiming.ValidateForWrite(
                exception.ReplacementTime,
                "replacementTime",
                timeZone,
                zone,
                writeTimeUtc);
            if (replacementTime.IsAllDay != time.IsAllDay)
            {
                throw Invalid("replacementTime must use the same timed or all-day kind as the series.");
            }

            var title = exception.Title is null
                ? null
                : CalendarText.RequireSingleLineText(
                    exception.Title,
                    "exception.title",
                    CalendarLimits.MaxTitleLength);
            var description = exception.Description is null
                ? null
                : CalendarText.OptionalPlainText(
                    exception.Description,
                    "exception.description",
                    CalendarLimits.MaxDescriptionLength);
            var location = exception.Location is null
                ? null
                : CalendarText.OptionalPlainText(
                    exception.Location,
                    "exception.location",
                    CalendarLimits.MaxLocationLength);
            var meetingUrl = exception.MeetingUrl is null
                ? null
                : CalendarText.OptionalMeetingUrl(exception.MeetingUrl);
            var reminders = exception.Reminders is null
                ? null
                : CalendarParticipants.NormalizeReminders(exception.Reminders);

            normalized.Add(new CalendarOccurrenceException(
                eventId,
                key,
                exception.Action,
                replacementTime,
                title,
                description,
                location,
                meetingUrl,
                reminders));
        }

        return normalized
            .OrderBy(item => item.OccurrenceKey, StringComparer.Ordinal)
            .ToArray();
    }

    private static string RequireTimeZone(string? value)
    {
        try
        {
            return PlatformTimeZones.RequireIana(value);
        }
        catch (ArgumentException exception)
        {
            throw Invalid(exception.Message);
        }
    }

    private static CalendarValidationException Invalid(string message) => new(message);
}
