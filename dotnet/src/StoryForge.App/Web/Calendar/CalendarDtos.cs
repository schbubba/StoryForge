using System.Globalization;
using StoryForge.App.Security;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record PlatformCalendarDto(
    string CalendarId,
    string OrganizationId,
    string Scope,
    string? OwnerUserId,
    string? ProjectId,
    string Name,
    string? Description,
    string TimeZone,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record PlatformCalendarListDto(
    IReadOnlyList<PlatformCalendarDto> Calendars);

internal sealed record PlatformCalendarRecurrenceDto(
    string Frequency,
    int Interval,
    IReadOnlyList<string> ByDay,
    int? Count,
    string? Until);

internal sealed record PlatformCalendarOccurrenceExceptionDto(
    string OccurrenceKey,
    string Action,
    bool? AllDay,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt,
    DateOnly? StartDate,
    DateOnly? EndDateExclusive,
    string? Title,
    string? Description,
    string? Location,
    string? MeetingUrl,
    IReadOnlyList<PlatformCalendarReminderDto>? Reminders);

internal sealed record PlatformCalendarParticipantDto(
    string UserId,
    string Role,
    string Response);

internal sealed record PlatformCalendarReminderDto(
    int MinutesBefore,
    string Method);

internal sealed record PlatformCalendarEventDto(
    string EventId,
    string CalendarId,
    string OrganizationId,
    string OrganizerUserId,
    string Title,
    string? Description,
    string? Location,
    string? MeetingUrl,
    string Visibility,
    string Status,
    bool AllDay,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt,
    DateOnly? StartDate,
    DateOnly? EndDateExclusive,
    string TimeZone,
    PlatformCalendarRecurrenceDto? Recurrence,
    IReadOnlyList<PlatformCalendarOccurrenceExceptionDto> Exceptions,
    IReadOnlyList<PlatformCalendarParticipantDto> Participants,
    IReadOnlyList<PlatformCalendarReminderDto> Reminders,
    int Sequence,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CancelledAt);

internal sealed record PlatformCalendarEventBusyDto(
    string EventId,
    string CalendarId,
    string Visibility,
    string Status,
    bool AllDay,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt,
    DateOnly? StartDate,
    DateOnly? EndDateExclusive,
    string TimeZone,
    int Sequence,
    int Version,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CancelledAt);

internal sealed record PlatformCalendarDeletedDto(
    bool Deleted,
    string CalendarId);

internal static class CalendarDtoMapper
{
    public static PlatformCalendarDto Calendar(CalendarRecord calendar) =>
        new(
            calendar.CalendarId,
            calendar.OrganizationId,
            ScopeToken(calendar.Scope),
            calendar.OwnerUserId,
            calendar.ProjectId,
            calendar.Name,
            calendar.Description,
            calendar.TimeZone,
            calendar.Status == CalendarStatus.Archived ? "archived" : "active",
            calendar.Version,
            calendar.CreatedAt,
            calendar.UpdatedAt);

    public static PlatformCalendarEventDto Event(CalendarEventRecord calendarEvent)
    {
        var timed = calendarEvent.Time as CalendarEventTime.Timed;
        var allDay = calendarEvent.Time as CalendarEventTime.AllDay;
        return new PlatformCalendarEventDto(
            calendarEvent.EventId,
            calendarEvent.CalendarId,
            calendarEvent.OrganizationId,
            calendarEvent.OrganizerUserId,
            calendarEvent.Title,
            calendarEvent.Description,
            calendarEvent.Location,
            calendarEvent.MeetingUrl,
            VisibilityToken(calendarEvent.Visibility),
            StatusToken(calendarEvent.Status),
            calendarEvent.Time.IsAllDay,
            timed?.StartAt,
            timed?.EndAt,
            allDay?.StartDate,
            allDay?.EndDateExclusive,
            calendarEvent.TimeZone,
            calendarEvent.Recurrence is null ? null : Recurrence(calendarEvent.Recurrence),
            calendarEvent.Exceptions.Select(Exception).ToArray(),
            calendarEvent.Participants.Select(Participant).ToArray(),
            calendarEvent.Reminders.Select(Reminder).ToArray(),
            calendarEvent.Sequence,
            calendarEvent.Version,
            calendarEvent.CreatedAt,
            calendarEvent.UpdatedAt,
            calendarEvent.CancelledAt);
    }

    public static PlatformCalendarEventBusyDto Busy(CalendarEventBusyProjection busy)
    {
        var timed = busy.Time as CalendarEventTime.Timed;
        var allDay = busy.Time as CalendarEventTime.AllDay;
        return new PlatformCalendarEventBusyDto(
            busy.EventId,
            busy.CalendarId,
            "busy",
            StatusToken(busy.Status),
            busy.Time.IsAllDay,
            timed?.StartAt,
            timed?.EndAt,
            allDay?.StartDate,
            allDay?.EndDateExclusive,
            busy.TimeZone,
            busy.Sequence,
            busy.Version,
            busy.UpdatedAt,
            busy.CancelledAt);
    }

    public static PlatformCalendarRecurrenceDto Recurrence(CalendarRecurrenceRule rule) =>
        new(
            rule.Frequency == CalendarRecurrenceFrequency.Daily ? "DAILY" : "WEEKLY",
            rule.Interval,
            rule.ByDay.Select(WeekdayToken).ToArray(),
            rule.Count,
            rule.Until switch
            {
                CalendarRecurrenceUntil.LocalDate local =>
                    local.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                CalendarRecurrenceUntil.UtcInstant instant =>
                    instant.Utc.ToUniversalTime().UtcDateTime.ToString(
                        "yyyy-MM-ddTHH:mm:ssZ",
                        CultureInfo.InvariantCulture),
                _ => null,
            });

    public static PlatformCalendarOccurrenceExceptionDto Exception(
        CalendarOccurrenceException exception)
    {
        var timed = exception.ReplacementTime as CalendarEventTime.Timed;
        var allDay = exception.ReplacementTime as CalendarEventTime.AllDay;
        return new PlatformCalendarOccurrenceExceptionDto(
            exception.OccurrenceKey,
            exception.Action == CalendarOccurrenceExceptionAction.Cancelled
                ? "cancelled"
                : "modified",
            exception.ReplacementTime?.IsAllDay,
            timed?.StartAt,
            timed?.EndAt,
            allDay?.StartDate,
            allDay?.EndDateExclusive,
            exception.Title,
            exception.Description,
            exception.Location,
            exception.MeetingUrl,
            exception.Reminders?.Select(Reminder).ToArray());
    }

    public static PlatformCalendarParticipantDto Participant(CalendarParticipant participant) =>
        new(
            participant.UserId,
            participant.Role == CalendarParticipantRole.Organizer ? "organizer" : "attendee",
            ResponseToken(participant.Response));

    public static PlatformCalendarReminderDto Reminder(CalendarReminder reminder) =>
        new(reminder.MinutesBeforeStart, "display");

    public static string ScopeToken(CalendarScope scope) => scope switch
    {
        CalendarScope.Personal => "personal",
        CalendarScope.Organization => "organization",
        CalendarScope.Project => "project",
        _ => "personal",
    };

    public static string VisibilityToken(CalendarEventVisibility visibility) =>
        visibility == CalendarEventVisibility.Private ? "private" : "default";

    public static string StatusToken(CalendarEventStatus status) => status switch
    {
        CalendarEventStatus.Tentative => "tentative",
        CalendarEventStatus.Cancelled => "cancelled",
        _ => "confirmed",
    };

    public static string ResponseToken(CalendarParticipantResponse response) => response switch
    {
        CalendarParticipantResponse.Accepted => "accepted",
        CalendarParticipantResponse.Tentative => "tentative",
        CalendarParticipantResponse.Declined => "declined",
        _ => "pending",
    };

    public static string WeekdayToken(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "MO",
        DayOfWeek.Tuesday => "TU",
        DayOfWeek.Wednesday => "WE",
        DayOfWeek.Thursday => "TH",
        DayOfWeek.Friday => "FR",
        DayOfWeek.Saturday => "SA",
        _ => "SU",
    };
}
