using System.Text.Json.Nodes;

namespace StoryForge.Core.Workflows;

/// <summary>One resolved step request sent to a workflow runtime.</summary>
public sealed record WorkflowStepRequest(
    string RunId,
    string WorkflowId,
    string WorkflowVersion,
    string StepId,
    string TypeId,
    string TypeVersion,
    IReadOnlyDictionary<string, string> Configuration,
    IReadOnlyDictionary<string, JsonNode?> Inputs,
    string OutputName,
    string? Provider = null,
    string? Model = null,
    WorkflowEvaluationFeedback? Feedback = null);

/// <summary>One step result returned by a workflow runtime.</summary>
public sealed record WorkflowStepResponse(
    string Status,
    IReadOnlyDictionary<string, JsonNode?> Outputs,
    IReadOnlyList<string> Diagnostics,
    string? Provider = null,
    string? Model = null,
    string? RequestId = null,
    WorkflowEvaluationResult? Evaluation = null)
{
    public bool Succeeded => string.Equals(Status, "succeeded", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Executes one resolved declarative step.</summary>
public interface IWorkflowStepRuntime
{
    Task<WorkflowStepResponse> ExecuteAsync(
        WorkflowStepRequest request,
        CancellationToken cancellationToken = default);
}
