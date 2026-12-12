using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>The declared shape of one array item in a data model.</summary>
public sealed record WorkflowArrayItem(
    WorkflowFieldType Type,
    string? Reference);
