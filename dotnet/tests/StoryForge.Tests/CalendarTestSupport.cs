using StoryForge.Calendar;

namespace StoryForge.Tests;

internal static class CalendarTestSupport
{
    public static readonly DateTimeOffset BaseTime =
        new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset DefaultStart =
        new(2026, 2, 10, 15, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset DefaultEnd =
        new(2026, 2, 10, 16, 0, 0, TimeSpan.Zero);

    public static CalendarRecord PersonalCalendar(
        string timeZone = "UTC",
        string? description = null,
        string calendarId = "cal_personal",
        string organizationId = "org_test",
        string? ownerUserId = "user_owner",
        string? projectId = null,
        string name = "Personal",
        CalendarStatus status = CalendarStatus.Active,
        int version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null) =>
        new(
            calendarId,
            organizationId,
            CalendarScope.Personal,
            ownerUserId,
            projectId,
            name,
            description,
            timeZone,
            status,
            version,
            createdAt ?? BaseTime,
            updatedAt ?? BaseTime);

    public static CalendarRecord SharedCalendar(
        CalendarScope scope = CalendarScope.Organization,
        string timeZone = "UTC",
        string? description = null,
        string calendarId = "cal_shared",
        string organizationId = "org_test",
        string? ownerUserId = null,
        string? projectId = null,
        string name = "Shared",
        CalendarStatus status = CalendarStatus.Active,
        int version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null) =>
        new(
            calendarId,
            organizationId,
            scope,
            ownerUserId,
            scope == CalendarScope.Project ? projectId ?? "proj_test" : projectId,
            name,
            description,
            timeZone,
            status,
            version,
            createdAt ?? BaseTime,
            updatedAt ?? BaseTime);

    public static CalendarEventRecord EventRecord(
        CalendarRecord calendar,
        CalendarEventTime? time = null,
        CalendarEventVisibility visibility = CalendarEventVisibility.Default,
        CalendarEventStatus status = CalendarEventStatus.Confirmed,
        string title = "Team sync",
        string? description = "Line one\nLine two",
        string? location = "Room 1",
        string? meetingUrl = null,
        string? timeZone = null,
        CalendarRecurrenceRule? recurrence = null,
        IReadOnlyList<CalendarOccurrenceException>? exceptions = null,
        IReadOnlyList<CalendarParticipant>? participants = null,
        IReadOnlyList<CalendarReminder>? reminders = null,
        string eventId = "cevt_test",
        string organizerUserId = "user_owner",
        int sequence = 0,
        int version = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? cancelledAt = null) =>
        new(
            eventId,
            calendar.CalendarId,
            calendar.OrganizationId,
            organizerUserId,
            title,
            description,
            location,
            meetingUrl,
            visibility,
            status,
            time ?? new CalendarEventTime.Timed(DefaultStart, DefaultEnd),
            timeZone ?? calendar.TimeZone,
            recurrence,
            exceptions ?? [],
            participants ?? [],
            reminders ?? [],
            sequence,
            version,
            createdAt ?? BaseTime,
            updatedAt ?? BaseTime,
            cancelledAt);
}
