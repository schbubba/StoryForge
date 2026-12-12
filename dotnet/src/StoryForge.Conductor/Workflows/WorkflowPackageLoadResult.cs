namespace StoryForge.Conductor.Workflows;

/// <summary>The outcome of loading one package. A package is returned only when valid.</summary>
public sealed record WorkflowPackageLoadResult(
    WorkflowPackage? Package,
    IReadOnlyList<WorkflowDiagnostic> Diagnostics)
{
    /// <summary>True when the package loaded and has no diagnostics.</summary>
    public bool IsValid => Package is not null && Diagnostics.Count == 0;
}
