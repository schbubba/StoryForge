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

internal sealed record OperationTimelineLinkDto(
    string Type,
    string Id,
    string? Relation,
    int? Version = null);

internal sealed record OperationTimelineEntryDto(
    long Sequence,
    string TimelineId,
    string? OperationId,
    string EntityType,
    string EntityId,
    string EventType,
    string ActorType,
    string? ActorId,
    string? CorrelationId,
    string SummaryCode,
    JsonElement Metadata,
    IReadOnlyList<OperationTimelineLinkDto> Links,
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

    public static OperationTimelineEntryDto Timeline(OperationTimelineEntryRecord entry)
    {
        var metadata = ParseJson(entry.MetadataJson);
        return new(
            entry.Sequence,
            entry.TimelineId,
            entry.OperationId,
            entry.EntityType,
            entry.EntityId,
            entry.EventType,
            entry.ActorType,
            entry.ActorId,
            TimelineCorrelationId(metadata),
            entry.SummaryCode,
            metadata,
            TimelineLinks(entry, metadata),
            entry.OccurredAt);
    }

    private static string? TimelineCorrelationId(JsonElement metadata)
    {
        if (metadata.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in new[] { "correlationId", "requestKey", "outboxId" })
        {
            if (metadata.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString();
            }
        }

        return null;
    }

    /// <summary>
    /// Typed navigation links for one timeline entry: the owning operation, the
    /// entity, linked work items, decisions, records, commitments, parties,
    /// queues and teams, and external project, run or artifact references.
    /// </summary>
    private static IReadOnlyList<OperationTimelineLinkDto> TimelineLinks(
        OperationTimelineEntryRecord entry,
        JsonElement metadata)
    {
        var links = new List<OperationTimelineLinkDto>();
        void Add(string? type, string? id, string? relation = null, int? version = null)
        {
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            if (links.Any(link =>
                    string.Equals(link.Type, type, StringComparison.Ordinal)
                    && string.Equals(link.Id, id, StringComparison.Ordinal)))
            {
                return;
            }

            links.Add(new OperationTimelineLinkDto(type, id, relation, version));
        }

        string? Text(string name) =>
            metadata.ValueKind == JsonValueKind.Object
            && metadata.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        int? Number(string name) =>
            metadata.ValueKind == JsonValueKind.Object
            && metadata.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
                ? number
                : null;

        Add("operation", entry.OperationId);
        if (entry.EntityType is not ("link" or "operation"))
        {
            Add(entry.EntityType, entry.EntityId);
        }

        Add("operation", Text("operationId"));
        Add("work_item", Text("workItemId"));
        Add("decision", Text("decisionId"));
        Add("record", Text("recordId"));
        Add("commitment", Text("commitmentId"));
        Add("party", Text("partyId"));
        Add("queue", Text("queueId"));
        Add("team", Text("teamId"));
        Add(Text("targetType"), Text("targetId"), Text("relation"), Number("targetVersion"));
        return links;
    }

    public static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(
            string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return document.RootElement.Clone();
    }
}
