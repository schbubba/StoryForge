namespace StoryForge.Calendar;

/// <summary>
/// Bounded limits from the platform calendar design. They are fixed values,
/// not caller-supplied configuration.
/// </summary>
public static class CalendarLimits
{
    public const int MaxIdLength = 128;
    public const int MaxCalendarNameLength = 160;
    public const int MaxCalendarDescriptionLength = 1000;
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 4000;
    public const int MaxLocationLength = 500;
    public const int MaxMeetingUrlLength = 2048;
    public const int MaxParticipants = 100;
    public const int MaxReminders = 5;
    public const int MinReminderMinutesBeforeStart = 0;
    public const int MaxReminderMinutesBeforeStart = 10080;
    public const int MinRecurrenceInterval = 1;
    public const int MaxRecurrenceInterval = 52;
    public const int MinRecurrenceCount = 1;
    public const int MaxRecurrenceCount = 500;
    public const int MaxRecurrenceUntilYears = 2;
    public const int MinTimedDurationMinutes = 1;
    public const int MaxTimedDurationDays = 366;
    public const int MaxAllDayRangeDays = 366;
    public const int MaxStorageHorizonPastYears = 2;
    public const int MaxStorageHorizonFutureYears = 10;
    public const int MaxRecurrenceTextLength = 512;
    public const int MaxOccurrencesPerExpansion = 500;
    public const int MaxExpansionWindowDays = 3660;
    public const int MaxOccurrenceExceptions = 500;
    public const int MaxFoldOctets = 75;
    public const int MaxTokenSelectorLength = 128;
    public const int MaxTokenHashLength = 256;
    public const int MaxSecretReferenceLength = 256;
    public const int MaxExternalIdLength = 512;
    public const int MaxOpaqueValueLength = 2048;
    public const int MaxJsonLength = 16384;
    public const int MaxSafeLabelLength = 200;
    public const int MaxErrorCodeLength = 80;
    public const int MaxIdempotencyKeyLength = 128;
}
