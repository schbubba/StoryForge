using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Operations;

/// <summary>Reconciles linked runs after dispatch and on host start.</summary>
internal interface IOperationsRunLinkReconciler
{
    RunReconciliationResult ReconcileLinkedRun(string organizationId, string runId);

    RunReconciliationResult ReconcileLinkedRuns();
}

internal sealed class OperationsRunLinkReconciler : IOperationsRunLinkReconciler
{
    private readonly WorkflowRunStore _runStore;
    private readonly OperationsRunObserver _observer;

    public OperationsRunLinkReconciler(
        WorkflowRunStore runStore,
        OperationsRunObserver observer)
    {
        _runStore = runStore ?? throw new ArgumentNullException(nameof(runStore));
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
    }

    public RunReconciliationResult ReconcileLinkedRun(
        string organizationId,
        string runId) =>
        _observer.ReconcileLinkedRun(_runStore, organizationId, runId);

    public RunReconciliationResult ReconcileLinkedRuns() =>
        _observer.ReconcileLinkedRuns(_runStore);
}
