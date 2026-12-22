namespace StoryForge.Operations;

public static class DirectoryStates
{
    public const string Active = "active";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) =>
        value is Active or Disabled;
}

public static class WorkItemStates
{
    public const string Open = "open";
    public const string Assigned = "assigned";
    public const string InProgress = "in_progress";
    public const string Blocked = "blocked";
    public const string WaitingForDecision = "waiting_for_decision";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    public static bool IsValid(string? value) =>
        value is Open or Assigned or InProgress or Blocked
            or WaitingForDecision or Done or Cancelled;

    public static bool IsTerminal(string? value) =>
        value is Done or Cancelled;

    public static bool CanTransition(string from, string to) =>
        (from, to) switch
        {
            (Open, Assigned) => true,
            (Open, Blocked) => true,
            (Open, WaitingForDecision) => true,
            (Open, Cancelled) => true,
            (Assigned, Open) => true,
            (Assigned, InProgress) => true,
            (Assigned, Blocked) => true,
            (Assigned, WaitingForDecision) => true,
            (Assigned, Cancelled) => true,
            (InProgress, Assigned) => true,
            (InProgress, Blocked) => true,
            (InProgress, WaitingForDecision) => true,
            (InProgress, Done) => true,
            (InProgress, Cancelled) => true,
            (Blocked, Open) => true,
            (Blocked, Assigned) => true,
            (Blocked, InProgress) => true,
            (Blocked, WaitingForDecision) => true,
            (Blocked, Cancelled) => true,
            (WaitingForDecision, Open) => true,
            (WaitingForDecision, InProgress) => true,
            (WaitingForDecision, Cancelled) => true,
            _ => false,
        };
}

public static class WorkItemAssigneeTypes
{
    public const string Person = "person";
    public const string Team = "team";
    public const string Queue = "queue";

    public static bool IsValid(string? value) =>
        value is Person or Team or Queue;
}

public static class WorkItemPriorities
{
    public const string Low = "low";
    public const string Normal = "normal";
    public const string High = "high";
    public const string Urgent = "urgent";

    public static bool IsValid(string? value) =>
        value is Low or Normal or High or Urgent;
}

public static class WorkItemCompletionCriteriaKinds
{
    public const string ManualConfirmation = "manual_confirmation";
    public const string DecisionRecorded = "decision_recorded";
    public const string LinkedRunSucceeded = "linked_run_succeeded";
    public const string ArtifactEvidence = "artifact_evidence";

    public static bool IsValid(string? value) =>
        value is ManualConfirmation or DecisionRecorded
            or LinkedRunSucceeded or ArtifactEvidence;
}

public sealed record WorkItemCompletionReadinessRecord(
    bool Ready,
    IReadOnlyList<string> Blockers);

public static class DecisionOutcomes
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string ChangeRequested = "change_requested";

    public static bool IsValid(string? value) =>
        value is Approved or Rejected or ChangeRequested;
}

public static class DecisionStatuses
{
    public const string Open = "open";
    public const string Recorded = "recorded";
}

public sealed record TeamRecord(
    string TeamId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    IReadOnlyList<string> MemberUserIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DisabledAt);

public sealed record TeamChangeResult(
    TeamRecord Previous,
    TeamRecord Current,
    IReadOnlyList<string> ChangedFields,
    string? TimelineId,
    bool Changed);

public sealed record QueueRecord(
    string QueueId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    IReadOnlyList<string> MemberUserIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DisabledAt);

public sealed record QueueChangeResult(
    QueueRecord Previous,
    QueueRecord Current,
    IReadOnlyList<string> ChangedFields,
    string? TimelineId,
    bool Changed);

public sealed record WorkItemRecord(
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
    string? BlockedReasonCode,
    string? CancellationReasonCode,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt);

public sealed record WorkItemCreateInput(
    string? Kind,
    string? Title,
    string? Description,
    string? Priority,
    string? OperationId,
    string? QueueId,
    DateTimeOffset? DueAt,
    IReadOnlyList<string>? CompletionCriteria,
    IReadOnlyList<string>? DependsOnWorkItemIds);

public sealed record WorkItemUpdateInput(
    string? Kind,
    string? Title,
    string? Description,
    string? Priority,
    string? QueueId,
    bool QueueSpecified,
    DateTimeOffset? DueAt,
    bool DueAtSpecified,
    IReadOnlyList<string>? CompletionCriteria,
    IReadOnlyList<string>? DependsOnWorkItemIds,
    bool DependenciesSpecified);

public sealed record WorkItemChangeResult(
    WorkItemRecord Previous,
    WorkItemRecord Current,
    IReadOnlyList<string> ChangedFields,
    string? PriorStatus,
    string? NewStatus,
    string? TimelineId,
    string? EventId,
    bool Changed);

public sealed record WorkItemAssignmentResult(
    WorkItemRecord Previous,
    WorkItemRecord Current,
    string? TimelineId,
    string? EventId,
    bool FirstAssignment);

public sealed record WorkItemDecisionRecord(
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

public sealed record WorkItemDecisionResult(
    WorkItemDecisionRecord Decision,
    WorkItemDecisionRecord? PreviousDecision,
    WorkItemRecord PreviousWorkItem,
    WorkItemRecord CurrentWorkItem,
    string? TimelineId,
    string? EventId,
    bool Changed);

public sealed record WorkItemDependencyRecord(
    string OrganizationId,
    string WorkItemId,
    string DependsOnWorkItemId,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt);

public sealed record WorkItemEventRecord(
    long Sequence,
    string EventId,
    string OrganizationId,
    string WorkItemId,
    string? OperationId,
    string EventType,
    string ActorType,
    string? ActorId,
    string SummaryCode,
    string MetadataJson,
    DateTimeOffset OccurredAt);
