using System.Text.Json;

namespace StoryForge.Operations;

public static class OperationsDefinitionKinds
{
    public const string OperationType = "operation_type";
    public const string RecordType = "record_type";

    public static bool IsValid(string? value) =>
        value is OperationType or RecordType;
}

public static class OperationsDefinitionStates
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Disabled = "disabled";
}

public static class OperationStates
{
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";
}

public static class OperationPriorities
{
    public const string Low = "low";
    public const string Normal = "normal";
    public const string High = "high";
    public const string Urgent = "urgent";

    public static bool IsValid(string? value) =>
        value is Low or Normal or High or Urgent;

    public static bool IsTerminal(string? state) =>
        state is OperationStates.Closed or OperationStates.Cancelled;
}

public static class PartyKinds
{
    public const string Person = "person";
    public const string Organization = "organization";

    public static bool IsValid(string? value) =>
        value is Person or Organization;
}

public static class CommitmentStates
{
    public const string Promised = "promised";
    public const string InProgress = "in_progress";
    public const string AtRisk = "at_risk";
    public const string Fulfilled = "fulfilled";
    public const string Breached = "breached";
    public const string Cancelled = "cancelled";

    public static bool IsTerminal(string? state) =>
        state is Fulfilled or Cancelled;
}

public static class CommitmentDeadlineKinds
{
    public const string Fixed = "fixed";
    public const string BusinessDays = "business_days";
    public const string BusinessHours = "business_hours";

    public static bool IsValid(string? value) =>
        value is Fixed or BusinessDays or BusinessHours;
}

public sealed record OperationsFieldItems(
    string Type,
    IReadOnlyList<string>? EnumValues = null,
    string? ReferenceType = null,
    string? ReferenceTypeKey = null);

public sealed record OperationsFieldDefinition(
    string Name,
    string Type,
    bool Required = false,
    bool Searchable = false,
    string? Sensitivity = null,
    int? MinLength = null,
    int? MaxLength = null,
    decimal? Min = null,
    decimal? Max = null,
    IReadOnlyList<string>? EnumValues = null,
    string? ReferenceType = null,
    string? ReferenceTypeKey = null,
    OperationsFieldItems? Items = null);

public sealed record OperationsRelationDefinition(
    string Name,
    string Target,
    string Cardinality,
    bool Required = false,
    string? TargetTypeKey = null);

public sealed record OperationTypeDefinitionDraft(
    string TypeKey,
    string Label,
    string? Description,
    OperationTypeDefinitionSchema Schema);

public sealed record RecordTypeDefinitionDraft(
    string TypeKey,
    string Label,
    string? Description,
    RecordTypeDefinitionSchema Schema);

public sealed record OperationTypeDefinitionSchema(
    string InitialState,
    IReadOnlyList<string> States,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Transitions,
    IReadOnlyList<OperationsFieldDefinition> Fields,
    IReadOnlyList<string> RequiredRelations,
    string? DefaultWorkTemplate,
    string? NumberingPolicy,
    string? RetentionHint);

public sealed record RecordTypeDefinitionSchema(
    string InitialState,
    IReadOnlyList<string> States,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Transitions,
    IReadOnlyList<OperationsFieldDefinition> Fields,
    IReadOnlyList<OperationsRelationDefinition> Relations);

public sealed record DefinitionVersionSummary(
    string OrganizationId,
    string DefinitionKind,
    string TypeKey,
    int Version,
    string Label,
    string? Description,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? DisabledAt);

public sealed record OperationTypeVersionRecord(
    string OrganizationId,
    string TypeKey,
    int Version,
    string Label,
    string? Description,
    OperationTypeDefinitionSchema Schema,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? DisabledAt);

public sealed record RecordTypeVersionRecord(
    string OrganizationId,
    string TypeKey,
    int Version,
    string Label,
    string? Description,
    RecordTypeDefinitionSchema Schema,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? DisabledAt);

public sealed record OperationRecord(
    string OperationId,
    string OrganizationId,
    string OperationTypeKey,
    int OperationTypeVersion,
    string Title,
    string? Description,
    string State,
    string Priority,
    string? CoordinatorUserId,
    string? PartyId,
    string FieldsJson,
    string? OutcomeCode,
    string? CancellationReasonCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ClosedAt,
    DateTimeOffset? CancelledAt);

public sealed record OperationUpdateInput(
    string? Title,
    string? Description,
    string? Priority,
    string? CoordinatorUserId,
    string? PartyId,
    JsonElement? Fields);

public sealed record OperationChangeResult(
    OperationRecord Previous,
    OperationRecord Current,
    IReadOnlyList<string> ChangedFields,
    string? PriorState,
    string? NewState,
    string? TimelineId,
    bool Changed);

public sealed record OperationLinkRecord(
    string OrganizationId,
    string LinkId,
    string? OperationId,
    string SourceType,
    string SourceId,
    string TargetType,
    string TargetId,
    string Relation,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt,
    int? TargetVersion = null);

public sealed record OperationLinkMutationResult(
    OperationLinkRecord Link,
    string? TimelineId);

public sealed record OperationLinkRemovalResult(
    OperationLinkRecord Previous,
    string? TimelineId);

public sealed record RecordRelationInput(
    string? Relation,
    string? TargetType,
    string? TargetId,
    string? TargetTypeKey = null);

public sealed record RecordRelationRecord(
    string RelationName,
    string TargetType,
    string TargetId,
    string? TargetTypeKey);

public sealed record RecordRecord(
    string RecordId,
    string OrganizationId,
    string RecordTypeKey,
    int RecordTypeVersion,
    string OperationId,
    string State,
    string FieldsJson,
    string? OwnerUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record OperationsIndexEntry(
    string FieldName,
    string Value);

public sealed record OperationsIndexFilter(
    string FieldName,
    string Value);

public sealed record RecordSnapshot(
    RecordRecord Record,
    IReadOnlyList<RecordRelationRecord> Relations,
    IReadOnlyList<OperationsIndexEntry> Index);

public sealed record RecordCreateResult(
    RecordSnapshot Snapshot,
    string TimelineId);

public sealed record RecordChangeResult(
    RecordSnapshot Previous,
    RecordSnapshot Current,
    IReadOnlyList<string> ChangedFields,
    string TimelineId,
    bool Changed);

public sealed record PartyRecord(
    string PartyId,
    string OrganizationId,
    string DisplayName,
    string Kind,
    string? ContactReference,
    string? LinkedRecordId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record PartyChangeResult(
    PartyRecord Previous,
    PartyRecord Current,
    IReadOnlyList<string> ChangedFields,
    string? TimelineId,
    bool Changed);

public sealed record CommitmentRecord(
    string CommitmentId,
    string OrganizationId,
    string OperationId,
    string Kind,
    string? Title,
    DateTimeOffset? DueAt,
    DateTimeOffset? ServiceWindowStart,
    DateTimeOffset? ServiceWindowEnd,
    string TimeZone,
    string? ResponsiblePartyId,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? FulfilledAt,
    DateTimeOffset? CancelledAt,
    string? CancellationReasonCode,
    string? CalendarId = null,
    string DeadlineKind = "fixed",
    int? DeadlineAmount = null,
    DateTimeOffset? DeadlineAnchorAt = null,
    DateTimeOffset? EffectiveDueAt = null,
    DateTimeOffset? BreachedAt = null);

public sealed record CommitmentDueInput(
    DateTimeOffset? DueAt,
    DateTimeOffset? ServiceWindowStart,
    DateTimeOffset? ServiceWindowEnd,
    string? TimeZone,
    string? CalendarId = null,
    string? DeadlineKind = null,
    int? DeadlineAmount = null);

public sealed record CommitmentChangeResult(
    CommitmentRecord Previous,
    CommitmentRecord Current,
    string TimelineId,
    bool Changed);

public sealed record OperationTimelineEntryRecord(
    long Sequence,
    string TimelineId,
    string OrganizationId,
    string? OperationId,
    string EntityType,
    string EntityId,
    string EventType,
    string ActorType,
    string? ActorId,
    string SummaryCode,
    string MetadataJson,
    DateTimeOffset OccurredAt);

public sealed record OperationsActor(string Type, string? Id);
