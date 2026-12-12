using StoryForge.Core.Workflows;

namespace StoryForge.Conductor.Workflows;

/// <summary>A data model loaded from a package-relative YAML file.</summary>
public sealed record WorkflowModelDefinition(
    string Id,
    string Name,
    string Version,
    WorkflowDataKind Kind,
    string Description,
    string SourcePath,
    IReadOnlyList<WorkflowModelField> Fields);
