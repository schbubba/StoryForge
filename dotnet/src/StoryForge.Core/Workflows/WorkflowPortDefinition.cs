namespace StoryForge.Core.Workflows;

/// <summary>One named input or output of a supported step type.</summary>
public sealed record WorkflowPortDefinition(
    string Name,
    WorkflowDataKind Kind,
    bool Required,
    string Description);
