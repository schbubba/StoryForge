namespace StoryForge.Conductor.Workflows;

/// <summary>The valid packages found below one configured directory.</summary>
public sealed record WorkflowPackageDiscoveryResult(
    IReadOnlyList<WorkflowPackage> Packages,
    IReadOnlyList<WorkflowDiagnostic> Diagnostics)
{
    /// <summary>True when every discovered package loaded.</summary>
    public bool IsValid => Diagnostics.Count == 0;
}
