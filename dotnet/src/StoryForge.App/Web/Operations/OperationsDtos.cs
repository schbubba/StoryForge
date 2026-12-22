using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record OperationDto(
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
    JsonElement Fields,
    string? OutcomeCode,
    string? CancellationReasonCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ClosedAt,
    DateTimeOffset? CancelledAt);

internal sealed record RecordRelationDto(
    string Relation,
    string TargetType,
    string TargetId,
    string? TargetTypeKey);

internal sealed record OperationRecordDto(
    string RecordId,
    string OrganizationId,
    string OperationId,
    string RecordTypeKey,
    int RecordTypeVersion,
    string State,
    JsonElement Data,
    string? OwnerUserId,
    IReadOnlyList<RecordRelationDto> Relations,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record OperationTimelineEntryDto(
    long Sequence,
    string TimelineId,
    string? OperationId,
    string EntityType,
    string EntityId,
    string EventType,
    string ActorType,
    string? ActorId,
    string SummaryCode,
    JsonElement Metadata,
    DateTimeOffset OccurredAt);

internal sealed record DefinitionSampleDto(
    string SampleKey,
    string Version,
    string? Title,
    IReadOnlyList<OperationTypeDefinitionDraft> OperationTypes,
    IReadOnlyList<RecordTypeDefinitionDraft> RecordTypes);

internal sealed record ImportedDefinitionDto(
    string TypeKey,
    int Version,
    string State,
    bool Reused);

internal sealed record DefinitionImportResultDto(
    string SampleKey,
    string Version,
    IReadOnlyList<ImportedDefinitionDto> OperationTypes,
    IReadOnlyList<ImportedDefinitionDto> RecordTypes);

internal static class OperationsDtoMapper
{
    public static OperationDto Operation(OperationRecord record) =>
        new(
            record.OperationId,
            record.OrganizationId,
            record.OperationTypeKey,
            record.OperationTypeVersion,
            record.Title,
            record.Description,
            record.State,
            record.Priority,
            record.CoordinatorUserId,
            record.PartyId,
            ParseJson(record.FieldsJson),
            record.OutcomeCode,
            record.CancellationReasonCode,
            record.CreatedAt,
            record.UpdatedAt,
            record.ClosedAt,
            record.CancelledAt);

    public static OperationRecordDto Record(RecordSnapshot snapshot)
    {
        var record = snapshot.Record;
        return new OperationRecordDto(
            record.RecordId,
            record.OrganizationId,
            record.OperationId,
            record.RecordTypeKey,
            record.RecordTypeVersion,
            record.State,
            ParseJson(record.FieldsJson),
            record.OwnerUserId,
            snapshot.Relations
                .Select(relation => new RecordRelationDto(
                    relation.RelationName,
                    relation.TargetType,
                    relation.TargetId,
                    relation.TargetTypeKey))
                .ToArray(),
            record.CreatedAt,
            record.UpdatedAt);
    }

    public static OperationTimelineEntryDto Timeline(OperationTimelineEntryRecord entry) =>
        new(
            entry.Sequence,
            entry.TimelineId,
            entry.OperationId,
            entry.EntityType,
            entry.EntityId,
            entry.EventType,
            entry.ActorType,
            entry.ActorId,
            entry.SummaryCode,
            ParseJson(entry.MetadataJson),
            entry.OccurredAt);

    public static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(
            string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return document.RootElement.Clone();
    }
}
