namespace StoryForge.Core.Artifacts;

/// <summary>The explicit producer of one artifact version.</summary>
public static class ArtifactProducerKinds
{
    public const string WorkflowStep = "workflow_step";
    public const string Upload = "upload";
    public const string ReportGeneration = "report_generation";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        WorkflowStep,
        Upload,
        ReportGeneration,
    };

    public static bool IsKnown(string? kind) => kind is not null && Known.Contains(kind);
}

/// <summary>The owner scope of one artifact version.</summary>
public static class ArtifactOwnerScopes
{
    public const string Project = "project";
    public const string Organization = "organization";
}
