namespace StoryForge.Conductor.Workflows;

/// <summary>One output produced by a workflow step.</summary>
public sealed record WorkflowStepOutput(
    string Name,
    string ModelPath);
