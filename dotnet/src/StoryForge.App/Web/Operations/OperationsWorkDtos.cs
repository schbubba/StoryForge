using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record TeamDto(
    string TeamId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    IReadOnlyList<string> MemberUserIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DisabledAt);

internal sealed record QueueDto(
    string QueueId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    IReadOnlyList<string> MemberUserIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DisabledAt);

internal sealed record WorkItemDto(
    string WorkItemId,
    string OrganizationId,
    string? OperationId,
    string? QueueId,
    string Kind,
    string Title,
    string? Description,
    string Status,
    string Priority,
    string? AssigneeType,
    string? AssigneeId,
    DateTimeOffset? DueAt,
    IReadOnlyList<string> CompletionCriteria,
    IReadOnlyList<string> DependsOnWorkItemIds,
    string? BlockedReasonCode,
    string? CancellationReasonCode,
    bool ReadyForCompletion,
    IReadOnlyList<string> CompletionBlockers,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt);

internal sealed record WorkItemDependencyDto(
    string WorkItemId,
    string DependsOnWorkItemId,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt);

internal sealed record WorkItemEventDto(
    long Sequence,
    string EventId,
    string OrganizationId,
    string WorkItemId,
    string? OperationId,
    string EventType,
    string ActorType,
    string? ActorId,
    string SummaryCode,
    JsonElement Metadata,
    DateTimeOffset OccurredAt);

internal sealed record WorkItemDecisionDto(
    string DecisionId,
    string OrganizationId,
    string WorkItemId,
    string? OperationId,
    string Prompt,
    DateTimeOffset? DueAt,
    string Status,
    string? Outcome,
    string? Note,
    string? DeciderUserId,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DecidedAt);

internal sealed record WorkItemDecisionResponseDto(
    WorkItemDecisionDto Decision,
    WorkItemDto WorkItem);

internal sealed record WorkItemDecisionInboxItemDto(
    WorkItemDecisionDto Decision,
    string WorkItemTitle,
    string WorkItemStatus);

internal static class OperationsWorkDtoMapper
{
    public static TeamDto Team(TeamRecord record) =>
        new(
            record.TeamId,
            record.OrganizationId,
            record.Name,
            record.Description,
            record.Status,
            record.MemberUserIds,
            record.CreatedAt,
            record.UpdatedAt,
            record.DisabledAt);

    public static QueueDto Queue(QueueRecord record) =>
        new(
            record.QueueId,
            record.OrganizationId,
            record.Name,
            record.Description,
            record.Status,
            record.MemberUserIds,
            record.CreatedAt,
            record.UpdatedAt,
            record.DisabledAt);

    public static WorkItemDto WorkItem(
        WorkItemRecord record,
        IReadOnlyList<WorkItemDependencyRecord> dependencies,
        WorkItemCompletionReadinessRecord? readiness) =>
        new(
            record.WorkItemId,
            record.OrganizationId,
            record.OperationId,
            record.QueueId,
            record.Kind,
            record.Title,
            record.Description,
            record.Status,
            record.Priority,
            record.AssigneeType,
            record.AssigneeId,
            record.DueAt,
            record.CompletionCriteria,
            dependencies.Select(item => item.DependsOnWorkItemId).ToArray(),
            record.BlockedReasonCode,
            record.CancellationReasonCode,
            readiness?.Ready ?? true,
            readiness?.Blockers ?? [],
            record.Version,
            record.CreatedAt,
            record.UpdatedAt,
            record.CompletedAt,
            record.CancelledAt);

    public static WorkItemDependencyDto Dependency(WorkItemDependencyRecord record) =>
        new(
            record.WorkItemId,
            record.DependsOnWorkItemId,
            record.CreatedByUserId,
            record.CreatedAt);

    public static WorkItemEventDto Event(WorkItemEventRecord record) =>
        new(
            record.Sequence,
            record.EventId,
            record.OrganizationId,
            record.WorkItemId,
            record.OperationId,
            record.EventType,
            record.ActorType,
            record.ActorId,
            record.SummaryCode,
            OperationsDtoMapper.ParseJson(record.MetadataJson),
            record.OccurredAt);

    public static WorkItemDecisionDto Decision(WorkItemDecisionRecord record) =>
        new(
            record.DecisionId,
            record.OrganizationId,
            record.WorkItemId,
            record.OperationId,
            record.Prompt,
            record.DueAt,
            record.Status,
            record.Outcome,
            record.Note,
            record.DeciderUserId,
            record.CreatedByUserId,
            record.CreatedAt,
            record.UpdatedAt,
            record.DecidedAt);

    public static WorkItemDecisionInboxItemDto DecisionInbox(
        WorkItemDecisionInboxRecord record) =>
        new(
            Decision(record.Decision),
            record.WorkItemTitle,
            record.WorkItemStatus);
}
