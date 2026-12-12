namespace StoryForge.Core.Workflows;

/// <summary>One configuration value accepted by a supported step type.</summary>
public sealed record WorkflowConfigurationDefinition(
    string Name,
    WorkflowFieldType Type,
    bool Required,
    string Description);
