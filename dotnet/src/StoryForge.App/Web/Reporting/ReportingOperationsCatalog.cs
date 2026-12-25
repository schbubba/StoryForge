using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Allowlisted Operations report catalog. Fields are the existing Phase 7
/// projections with personal/contact/assignee columns and raw event payloads
/// removed for the first-slice defaults.
/// </summary>
internal static class ReportingOperationsCatalog
{
    public const string SummaryProviderId = "operations.summary";

    public static readonly IReadOnlyList<string> DatasetKeys =
        ["operations", "work_items", "commitments", "reservations", "resources", "events"];

    private static readonly ReportCatalog Catalog = ReportCatalogDefaults.Create();

    public static ReportDatasetDescriptor Summary { get; } =
        Catalog.FindDataset(SummaryProviderId)!;

    public static ReportDatasetDescriptor Dataset(string key) =>
        Catalog.FindDataset($"operations.{key}") ?? Catalog.FindDataset("operations.events")!;
}
