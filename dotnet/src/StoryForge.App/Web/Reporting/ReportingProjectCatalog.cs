using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>Allowlisted project and artifact reporting catalog metadata.</summary>
internal static class ReportingProjectCatalog
{
    public const string MetadataProviderId = "project.metadata";
    public const string ArtifactProviderId = "project.artifact";
    public const string DeliverableProviderId = "project.deliverable";

    private static readonly ReportCatalog Catalog = ReportCatalogDefaults.Create();

    public static ReportDatasetDescriptor Metadata { get; } =
        Catalog.FindDataset(MetadataProviderId)!;

    public static ReportDatasetDescriptor Artifact { get; } =
        Catalog.FindDataset(ArtifactProviderId)!;

    public static ReportDatasetDescriptor Deliverable { get; } =
        Catalog.FindDataset(DeliverableProviderId)!;
}
