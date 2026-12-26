using System.Text.Json.Serialization;
using StoryForge.App.Security;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal static class CalendarEntryTypes
{
    public const string NativeEvent = "native_event";
    public const string Commitment = "commitment";
    public const string WorkItem = "work_item";
    public const string Decision = "decision";
    public const string Reservation = "reservation";
    public const string AutomationTrigger = "automation_trigger";

    public static readonly IReadOnlyList<string> All =
    [
        NativeEvent,
        Commitment,
        WorkItem,
        Decision,
        Reservation,
        AutomationTrigger,
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

internal static class CalendarEntryLimits
{
    public const int DefaultPageLimit = 200;
    public const int MaxPageLimit = 500;
    public const int MaxRangeDays = 93;
    public const int MaxEntriesPerSource = 2000;
    public const int MaxCursorLength = 2048;
}

internal sealed record PlatformCalendarEntriesSourceDto(
    string SourceType,
    string SourceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? CalendarId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ReservationSetId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? OperationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ProjectId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ResourceId = null);

internal sealed record PlatformCalendarEntryDto(
    string EntryId,
    string EntryType,
    PlatformCalendarEntriesSourceDto Source,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DateTimeOffset? StartAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DateTimeOffset? EndAt,
    bool PointInTime,
    bool AllDay,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DateOnly? StartDate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DateOnly? EndDateExclusive,
    string TimeZone,
    string Status,
    string Category,
    string Visibility,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? DeepLink,
    bool EditableInCalendar,
    IReadOnlyList<string> AllowedActions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? SourceVersion = null);

internal sealed record CalendarEntriesRangeDto(
    DateTimeOffset From,
    DateTimeOffset To);

internal sealed record CalendarSourceStatusDto(
    string Source,
    string Status,
    int Count,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ReasonCode = null);

internal sealed record PlatformCalendarEntriesDto(
    DateTimeOffset AsOf,
    DateTimeOffset GeneratedAt,
    string DisplayTimeZone,
    CalendarEntriesRangeDto Range,
    IReadOnlyList<PlatformCalendarEntryDto> Entries,
    string? NextCursor,
    bool Truncated,
    IReadOnlyList<CalendarSourceStatusDto> SourceStatus);

internal sealed record CalendarEntriesRequest(
    DateTimeOffset From,
    DateTimeOffset To,
    string? RequestedTimeZone,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> CalendarIds,
    string? ProjectId,
    string? OperationId,
    string? ResourceId,
    bool IncludeCancelled,
    DateTimeOffset? RequestedAsOf,
    int Limit,
    string? Cursor);

internal sealed record CalendarEntriesContext(
    string OrganizationId,
    RbacPrincipal Principal,
    DateTimeOffset From,
    DateTimeOffset To,
    DateTimeOffset AsOf,
    string DisplayTimeZone,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> CalendarIds,
    string? ProjectId,
    string? OperationId,
    string? ResourceId,
    bool IncludeCancelled)
{
    public bool RequestsSource(string source) =>
        Sources.Contains(source, StringComparer.Ordinal);
}

internal sealed record CalendarEntryCandidate(
    PlatformCalendarEntryDto Entry,
    DateTimeOffset SortAt);

internal sealed record CalendarProviderOutcome(
    string Source,
    IReadOnlyList<CalendarEntryCandidate> Entries,
    bool Truncated = false,
    bool Forbidden = false,
    string? UnavailableReason = null)
{
    public static CalendarProviderOutcome Ok(
        string source,
        IReadOnlyList<CalendarEntryCandidate> entries,
        bool truncated = false) =>
        new(source, entries, truncated);

    public static CalendarProviderOutcome Denied(string source) =>
        new(source, [], Forbidden: true);

    public static CalendarProviderOutcome Unavailable(string source, string reason) =>
        new(source, [], UnavailableReason: reason);
}

internal interface ICalendarEntryProvider
{
    string Source { get; }

    CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken);
}
