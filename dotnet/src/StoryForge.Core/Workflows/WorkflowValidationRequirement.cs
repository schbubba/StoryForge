namespace StoryForge.Core.Workflows;

/// <summary>A validation rule that every use of a step type must satisfy.</summary>
public sealed record WorkflowValidationRequirement(
    string Id,
    string Description);
