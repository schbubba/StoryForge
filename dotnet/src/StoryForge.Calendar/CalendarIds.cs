namespace StoryForge.Calendar;

/// <summary>Opaque calendar identifiers with stable prefixes.</summary>
public static class CalendarIds
{
    public static string NewCalendar() => New("cal");

    public static string NewEvent() => New("cevt");

    public static string NewOccurrence() => New("cocc");

    public static string NewFeed() => New("feed");

    public static string NewConnection() => New("cconn");

    public static string NewSyncBinding() => New("bind");

    public static string NewSyncMapping() => New("map");

    public static string NewSyncConflict() => New("conf");

    public static string NewSyncOutbox() => New("cout");

    private static string New(string prefix) =>
        $"{prefix}_{Guid.NewGuid():N}";
}
