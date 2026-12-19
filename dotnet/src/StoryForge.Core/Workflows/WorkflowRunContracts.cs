using System.Text.Json.Nodes;
using StoryForge.Core.Diagnostics;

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
    WorkflowEvaluationFeedback? Feedback = null,
    string? ServiceKind = null,
    string? Operation = null,
    string? ConnectionId = null,
    string? CapabilityToken = null,
    int? Attempt = null,
    string? ProjectId = null,
    JsonObject? OutputSchema = null,
    string? TraceId = null);

/// <summary>One step result returned by a workflow runtime.</summary>
public sealed record WorkflowStepResponse(
    string Status,
    IReadOnlyDictionary<string, JsonNode?> Outputs,
    IReadOnlyList<string> Diagnostics,
    string? Provider = null,
    string? Model = null,
    string? RequestId = null,
    WorkflowEvaluationResult? Evaluation = null,
    IReadOnlyList<DiagnosticEvent>? DiagnosticEvents = null)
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

/// <summary>The result of a runtime contract compatibility check.</summary>
public sealed record WorkflowRuntimeCompatibilityResult(
    bool Compatible,
    string? Detail);

/// <summary>
/// Checks that a runtime accepts the step payload contract before a run sends
/// work to it. Runtimes without a health contract do not implement this.
/// </summary>
public interface IWorkflowRuntimeCompatibility
{
    Task<WorkflowRuntimeCompatibilityResult> CheckCompatibilityAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>The bytes of one runtime artifact and their media type.</summary>
public sealed record WorkflowArtifactContent(byte[] Bytes, string MediaType);

/// <summary>Reads a binary artifact produced by a workflow step.</summary>
public interface IWorkflowArtifactReader
{
    Task<WorkflowArtifactContent> ReadAsync(
        string artifactId,
        CancellationToken cancellationToken = default);
}

/// <summary>The runtime could not provide one stored artifact.</summary>
public sealed class WorkflowArtifactReadException : Exception
{
    public WorkflowArtifactReadException(string message)
        : base(message)
    {
    }
}
