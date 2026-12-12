namespace StoryForge.Core.Workflows;

/// <summary>
/// One platform capability a workflow package can require. A capability is a
/// platform operation, not a provider or an implementation.
/// </summary>
public sealed record WorkflowCapabilityDefinition(
    string Id,
    string Version,
    string Description);
