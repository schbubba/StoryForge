namespace StoryForge.Core.Workflows;

/// <summary>
/// The capabilities this build provides. A package declares the ones it needs;
/// the runtime must supply them before the package can run.
/// </summary>
public static class WorkflowCapabilities
{
    /// <summary>All supported capabilities, in declaration order.</summary>
    public static IReadOnlyList<WorkflowCapabilityDefinition> Platform { get; } =
    [
        new(
            "text-generation",
            "1.0.0",
            "Turn a structured request into text or a structured plan."),
    ];
}
