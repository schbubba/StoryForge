namespace StoryForge.Core.Workflows;

/// <summary>
/// What the runtime must provide to execute a step type. The package names the
/// requirement; it does not select a provider or name an implementation.
/// </summary>
public sealed record WorkflowExecutionRequirement(
    string Runtime,
    IReadOnlyList<string> Capabilities);
