namespace StoryForge.Calendar;

/// <summary>
/// Event timing. Timed events store UTC instants; all-day events store local
/// dates with an exclusive end date. An all-day event is never a UTC midnight
/// instant.
/// </summary>
public abstract record CalendarEventTime
{
    public abstract bool IsAllDay { get; }

    public sealed record Timed(DateTimeOffset StartAt, DateTimeOffset EndAt) : CalendarEventTime
    {
        public override bool IsAllDay => false;
    }

    public sealed record AllDay(DateOnly StartDate, DateOnly EndDateExclusive) : CalendarEventTime
    {
        public override bool IsAllDay => true;
    }
}

/// <summary>
/// Recurrence UNTIL bound. All-day series use an inclusive local date; timed
/// series use a UTC instant.
/// </summary>
public abstract record CalendarRecurrenceUntil
{
    public sealed record LocalDate(DateOnly Date) : CalendarRecurrenceUntil;

    public sealed record UtcInstant(DateTimeOffset Utc) : CalendarRecurrenceUntil;
}

/// <summary>
/// Canonical first-release recurrence fields. Arbitrary RRULE text is not stored.
/// </summary>
public sealed record CalendarRecurrenceRule(
    CalendarRecurrenceFrequency Frequency,
    int Interval,
    IReadOnlyList<DayOfWeek> ByDay,
    int? Count,
    CalendarRecurrenceUntil? Until);

public sealed record CalendarRecord(
    string CalendarId,
    string OrganizationId,
    CalendarScope Scope,
    string? OwnerUserId,
    string? ProjectId,
    string Name,
    string? Description,
    string TimeZone,
    CalendarStatus Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CalendarParticipant(
    string UserId,
    CalendarParticipantRole Role,
    CalendarParticipantResponse Response);

/// <summary>
/// A stored relative reminder offset. Reminders are exported as VALARM only;
/// this model has no delivery channel or delivery state.
/// </summary>
public sealed record CalendarReminder(int MinutesBeforeStart);

public sealed record CalendarOccurrenceException(
    string EventId,
    string OccurrenceKey,
    CalendarOccurrenceExceptionAction Action,
    CalendarEventTime? ReplacementTime = null,
    string? Title = null,
    string? Description = null,
    string? Location = null,
    string? MeetingUrl = null,
    IReadOnlyList<CalendarReminder>? Reminders = null);

public sealed record CalendarEventRecord(
    string EventId,
    string CalendarId,
    string OrganizationId,
    string OrganizerUserId,
    string Title,
    string? Description,
    string? Location,
    string? MeetingUrl,
    CalendarEventVisibility Visibility,
    CalendarEventStatus Status,
    CalendarEventTime Time,
    string TimeZone,
    CalendarRecurrenceRule? Recurrence,
    IReadOnlyList<CalendarOccurrenceException> Exceptions,
    IReadOnlyList<CalendarParticipant> Participants,
    IReadOnlyList<CalendarReminder> Reminders,
    int Sequence,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CancelledAt);

public sealed record CalendarOccurrence(
    string EventId,
    string OccurrenceKey,
    CalendarEventTime Time,
    CalendarEventStatus Status,
    bool IsOverride);

public sealed record CalendarExpansionResult(
    IReadOnlyList<CalendarOccurrence> Occurrences,
    bool Truncated);
