namespace StoryForge.Calendar;

public enum CalendarScope
{
    Personal,
    Organization,
    Project,
}

public enum CalendarStatus
{
    Active,
    Archived,
}

public enum CalendarEventVisibility
{
    Default,
    Private,
}

public enum CalendarEventStatus
{
    Tentative,
    Confirmed,
    Cancelled,
}

public enum CalendarParticipantRole
{
    Organizer,
    Attendee,
}

public enum CalendarParticipantResponse
{
    Pending,
    Accepted,
    Tentative,
    Declined,
}

public enum CalendarRecurrenceFrequency
{
    Daily,
    Weekly,
}

public enum CalendarOccurrenceExceptionAction
{
    Modified,
    Cancelled,
}
