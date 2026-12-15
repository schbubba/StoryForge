using System.Text.Json.Nodes;

namespace StoryForge.Core.Workflows;

/// <summary>One condition result inside an evaluation step result.</summary>
public sealed record WorkflowEvaluationConditionResult(
    string Id,
    string Field,
    string Operator,
    JsonNode? Expected,
    JsonNode? Actual,
    bool Passed,
    string Explanation);

/// <summary>
/// Internal structured result of an evaluation step. It is runtime metadata,
/// not a package data-model output, so later workflow steps cannot bind to it.
/// </summary>
public sealed record WorkflowEvaluationResult(
    string Method,
    bool Passed,
    string Summary,
    IReadOnlyList<WorkflowEvaluationConditionResult> Conditions);

/// <summary>
/// Internal feedback passed to the step a failed evaluation routes back to.
/// It is delivered on the request, not as ordinary workflow input data.
/// </summary>
public sealed record WorkflowEvaluationFeedback(
    string EvaluationStepId,
    int Attempt,
    bool Passed,
    string Summary,
    IReadOnlyList<WorkflowEvaluationConditionResult> Conditions);
