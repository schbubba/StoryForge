namespace StoryForge.Core.Workflows;

/// <summary>One configuration value accepted by a supported step type.</summary>
/// <remarks>
/// A declared default is part of the step contract: the conductor fills it when
/// the package leaves the value out, so the runtime never owns that policy. An
/// optional minimum and maximum bound an integer or number value.
/// </remarks>
public sealed record WorkflowConfigurationDefinition(
    string Name,
    WorkflowFieldType Type,
    bool Required,
    string Description,
    string? Default = null,
    decimal? Minimum = null,
    decimal? Maximum = null);
