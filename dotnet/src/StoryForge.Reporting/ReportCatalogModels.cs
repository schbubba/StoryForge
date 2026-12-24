namespace StoryForge.Reporting;

public sealed record ReportSourceReference(
    string SourceType,
    string SourceId,
    string? SourceVersion,
    string ProviderId,
    DateTimeOffset AsOf,
    int RowCount,
    string? SnapshotHash = null);

public sealed record ReportFieldDescriptor(
    string Name,
    string Label,
    string ValueType,
    string Sensitivity,
    bool Reportable,
    int? MaxLength = null);

public sealed record ReportDatasetDescriptor(
    string Id,
    string Label,
    string Description,
    IReadOnlyList<ReportFieldDescriptor> Fields,
    int DefaultRowLimit,
    int MaxRowLimit);

public sealed record ReportValue(
    string Type,
    string? Text = null,
    decimal? Number = null,
    bool? Boolean = null,
    DateTimeOffset? Timestamp = null);

public sealed record ReportDatasetColumn(
    string Name,
    string Label,
    string ValueType,
    string Sensitivity);

public sealed record ReportDatasetRow(IReadOnlyList<ReportValue> Cells);

public sealed record ReportDataset(
    string DatasetId,
    string ProviderId,
    IReadOnlyList<ReportDatasetColumn> Columns,
    IReadOnlyList<ReportDatasetRow> Rows,
    int TotalRowCount,
    int ReturnedRowCount,
    bool Truncated,
    DateTimeOffset AsOf,
    string TimeZone,
    IReadOnlyList<ReportSourceReference> SourceReferences,
    string? SnapshotHash = null);

public sealed record ReportCatalog(
    IReadOnlyList<ReportDatasetDescriptor> Datasets,
    IReadOnlySet<string> SupportedBlocks,
    ReportLimits? Limits = null)
{
    public ReportLimits EffectiveLimits => Limits ?? ReportLimits.Default;

    public ReportDatasetDescriptor? FindDataset(string id)
    {
        foreach (var dataset in Datasets ?? [])
        {
            if (string.Equals(dataset.Id, id, StringComparison.Ordinal))
            {
                return dataset;
            }
        }

        return null;
    }
}
