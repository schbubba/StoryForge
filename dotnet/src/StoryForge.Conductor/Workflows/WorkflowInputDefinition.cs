namespace StoryForge.Conductor.Workflows;

/// <summary>One named input supplied when a run starts.</summary>
public sealed record WorkflowInputDefinition(
    string Name,
    string ModelPath,
    bool Required,
    string? Description);
