namespace StoryForge.Core.Workflows;

/// <summary>
/// The platform contract for one supported step type. The contract describes
/// what the operation needs and produces; the Python runtime implements it.
/// </summary>
public sealed record WorkflowStepTypeDefinition(
    string Id,
    string Version,
    string Purpose,
    string Description,
    IReadOnlyList<WorkflowPortDefinition> Inputs,
    IReadOnlyList<WorkflowPortDefinition> Outputs,
    IReadOnlyList<WorkflowConfigurationDefinition> Configuration,
    WorkflowExecutionRequirement Execution,
    IReadOnlyList<WorkflowValidationRequirement> Validation,
    IReadOnlyList<string>? TemplateNames = null,
    string? ServiceKindPrefix = null,
    string? Operation = null);
