namespace StoryForge.Conductor.Workflows;

/// <summary>One input connection of a workflow step.</summary>
public sealed record WorkflowStepInput(
    string Name,
    string? ModelPath,
    string? From);
