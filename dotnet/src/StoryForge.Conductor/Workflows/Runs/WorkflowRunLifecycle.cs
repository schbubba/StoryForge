namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>One committed run lifecycle transition, safe to hand to an observer.</summary>
public sealed record WorkflowRunLifecycleNotification(
    string RunId,
    string? OrganizationId,
    string? ProjectId,
    string Status,
    string? Error,
    long Sequence,
    string EventType,
    string PayloadJson,
    DateTimeOffset OccurredAt);

/// <summary>
/// Host observation point called after a run transition commits. Conductor only
/// sees this neutral contract; operations and transport live in the host.
/// </summary>
public interface IWorkflowRunLifecycleObserver
{
    void RunTransitionCommitted(WorkflowRunLifecycleNotification notification);
}
