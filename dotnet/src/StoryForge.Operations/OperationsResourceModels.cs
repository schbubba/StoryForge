namespace StoryForge.Operations;

public static class OperationsResourceCapacityShapes
{
    public const string CalendarTime = "calendar_time";
    public const string Quantity = "quantity";
    public const string ExternalSlot = "external_slot";

    public static bool IsValid(string? value) =>
        value is CalendarTime or Quantity or ExternalSlot;
}

public static class OperationsResourceStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) => value is Active or Disabled;
}

public static class OperationsResourceReferenceTypes
{
    public const string User = "user";
    public const string Team = "team";
    public const string Agent = "agent";
    public const string Equipment = "equipment";
    public const string Room = "room";
    public const string Vehicle = "vehicle";
    public const string Inventory = "inventory";
    public const string External = "external";

    public static readonly IReadOnlyList<string> All =
    [
        User,
        Team,
        Agent,
        Equipment,
        Room,
        Vehicle,
        Inventory,
        External,
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

public static class OperationsResourceExceptionReasonCodes
{
    public const string Vacation = "vacation";
    public const string Maintenance = "maintenance";
    public const string Closure = "closure";
    public const string Unavailable = "unavailable";

    public static readonly IReadOnlyList<string> All =
    [
        Vacation,
        Maintenance,
        Closure,
        Unavailable,
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

public static class OperationsReservationStatuses
{
    public const string Held = "held";
    public const string Confirmed = "confirmed";
    public const string Cancelled = "cancelled";
    public const string Fulfilled = "fulfilled";
    public const string NoShow = "no_show";
    public const string Expired = "expired";

    public static bool IsValid(string? value) =>
        value is Held or Confirmed or Cancelled or Fulfilled or NoShow or Expired;

    public static bool IsBlocking(string? value) =>
        value is Held or Confirmed;

    public static bool IsTerminal(string? value) =>
        value is Cancelled or Fulfilled or NoShow or Expired;
}

public sealed record ResourceTypeWriteInput(
    string? Key,
    string? Name,
    string? Description,
    string? CapacityShape,
    int? MaxCapacity,
    int? DefaultCapacity,
    bool? AllowSameOperationOverlap,
    int? DefaultSetupBufferSeconds,
    int? DefaultTeardownBufferSeconds,
    int? DefaultMinGapSeconds,
    bool DescriptionSpecified = false);

public sealed record ResourceTypeRecord(
    string ResourceTypeId,
    string OrganizationId,
    string Key,
    string Name,
    string? Description,
    string CapacityShape,
    int MaxCapacity,
    int DefaultCapacity,
    bool AllowSameOperationOverlap,
    int DefaultSetupBufferSeconds,
    int DefaultTeardownBufferSeconds,
    int DefaultMinGapSeconds,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ResourceTypeChangeResult(
    ResourceTypeRecord? Previous,
    ResourceTypeRecord? Current,
    IReadOnlyList<string> ChangedFields,
    bool Changed);

public sealed record ResourceExceptionInput(
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? ReasonCode);

public sealed record ResourceExceptionRecord(
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string ReasonCode);

public sealed record ResourceWriteInput(
    string? ResourceTypeId,
    string? Name,
    string? Description,
    bool DescriptionSpecified,
    string? Status,
    string? TimeZone,
    string? CalendarId,
    bool CalendarIdSpecified,
    string? ReferenceType,
    string? ReferenceId,
    bool ReferenceSpecified,
    int? Capacity,
    string? Location,
    bool LocationSpecified,
    IReadOnlyList<OperationsCalendarWeeklyWindow>? WeeklyWindows,
    IReadOnlyList<ResourceExceptionInput>? Exceptions,
    int? SetupBufferSeconds,
    int? TeardownBufferSeconds,
    int? MinGapSeconds);

public sealed record ResourceRecord(
    string ResourceId,
    string OrganizationId,
    string ResourceTypeId,
    string ResourceTypeKey,
    string Name,
    string? Description,
    string Status,
    string CapacityShape,
    string TimeZone,
    string? CalendarId,
    string? ReferenceType,
    string? ReferenceId,
    int Capacity,
    string? Location,
    IReadOnlyList<OperationsCalendarWeeklyWindow> WeeklyWindows,
    IReadOnlyList<ResourceExceptionRecord> Exceptions,
    int SetupBufferSeconds,
    int TeardownBufferSeconds,
    int MinGapSeconds,
    bool AllowSameOperationOverlap,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ResourceChangeResult(
    ResourceRecord? Previous,
    ResourceRecord? Current,
    IReadOnlyList<string> ChangedFields,
    bool Changed);

public sealed record ResourceAvailabilityWindowRecord(
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    int RemainingCapacity);

public sealed record ResourceBlockingReservationRecord(
    string ReservationId,
    string ReservationSetId,
    string ResourceId,
    string Status,
    int Quantity,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    DateTimeOffset BlockedStartAt,
    DateTimeOffset BlockedEndAt,
    DateTimeOffset? HoldExpiresAt);

public sealed record ResourceAvailabilityRecord(
    string ResourceId,
    string ResourceTypeId,
    string CapacityShape,
    string TimeZone,
    DateTimeOffset From,
    DateTimeOffset To,
    DateTimeOffset AsOf,
    int Capacity,
    IReadOnlyList<ResourceAvailabilityWindowRecord> Windows,
    IReadOnlyList<ResourceBlockingReservationRecord> Conflicts,
    IReadOnlyList<ResourceExceptionRecord> Exceptions);

public sealed record ResourceAlternativeRecord(
    string ResourceId,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    int Quantity,
    int RemainingCapacity);

public sealed record ResourceAlternativesRecord(
    string ResourceId,
    DateTimeOffset From,
    DateTimeOffset To,
    DateTimeOffset AsOf,
    int Quantity,
    IReadOnlyList<ResourceAlternativeRecord> Alternatives);

public sealed record ReservationItemInput(
    string? ResourceId,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt,
    int? Quantity);

public sealed record ReservationSetCreateInput(
    IReadOnlyList<ReservationItemInput>? Items,
    string? OperationId = null,
    string? CommitmentId = null,
    string? WorkItemId = null,
    int? HoldMinutes = null);

public sealed record ReservationRecord(
    string ReservationId,
    string OrganizationId,
    string ReservationSetId,
    string ResourceId,
    string ResourceTypeId,
    string? OperationId,
    string? CommitmentId,
    string? WorkItemId,
    int Quantity,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    DateTimeOffset BlockedStartAt,
    DateTimeOffset BlockedEndAt,
    string Status,
    int Version,
    DateTimeOffset? HoldExpiresAt,
    int SetupBufferSeconds,
    int TeardownBufferSeconds,
    int MinGapSeconds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ReservationSetRecord(
    string ReservationSetId,
    string OrganizationId,
    string Status,
    int Version,
    string? OperationId,
    string? CommitmentId,
    string? WorkItemId,
    DateTimeOffset? HoldExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? FulfilledAt,
    DateTimeOffset? NoShowAt,
    IReadOnlyList<ReservationRecord> Items);

public sealed record ReservationSetChangeResult(
    ReservationSetRecord? Previous,
    ReservationSetRecord? Current,
    IReadOnlyList<string> ChangedFields,
    bool Changed);
