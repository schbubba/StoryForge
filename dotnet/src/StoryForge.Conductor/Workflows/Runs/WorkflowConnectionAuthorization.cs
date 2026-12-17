namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>One step needs a checked connection and a fresh capability token.</summary>
public sealed record WorkflowStepAuthorizationRequest(
    string RunId,
    string StepId,
    int Attempt,
    string ProjectId,
    string ServiceKind,
    string Operation,
    string ConnectionId,
    TimeSpan StepTimeout);

/// <summary>The host verified the grant and issued one capability token.</summary>
public sealed record WorkflowStepAuthorizationResult(
    string ServiceKind,
    string Operation,
    string ConnectionId,
    string CapabilityToken);

/// <summary>The host refused to dispatch a step because its connection is not usable.</summary>
public sealed class WorkflowConnectionException : Exception
{
    public WorkflowConnectionException(string code, string message)
        : base($"{code}: {message}")
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Host-owned connection checks and capability signing, called by the conductor.</summary>
public interface IWorkflowStepConnectionAuthorizer
{
    Task<WorkflowStepAuthorizationResult> AuthorizeAsync(
        WorkflowStepAuthorizationRequest request,
        CancellationToken cancellationToken = default);
}
