namespace StoryForge.Reporting;

public sealed record ReportDocumentAsset(
    string Id,
    string MediaType,
    string AltText,
    byte[] Content);

public sealed record ReportDocumentMetadata(
    string Title,
    string? Subtitle,
    string OrganizationLabel,
    string? ProjectLabel,
    DateTimeOffset GeneratedAt,
    DateTimeOffset AsOf,
    string TimeZone,
    string Locale,
    string ReportKey,
    int ReportVersion,
    string TemplateKey,
    int TemplateVersion,
    string RendererId,
    string RendererVersion,
    string Format,
    string Sensitivity);

public sealed record ReportKeyValueItem(string Key, string Label, string Value);

public sealed record ReportMetricItem(string Key, string Label, string Value, string? Unit = null);

public sealed record ReportTableColumn(
    string Name,
    string Label,
    string ValueType,
    string Alignment = ReportTextAlignments.Left,
    string? Format = null);

public sealed record ReportTableRow(IReadOnlyList<ReportValue> Cells);

public sealed record ReportLineageEntry(
    string SourceType,
    string SourceId,
    string? SourceVersion,
    string? Label,
    string? Detail);

public sealed record ReportChartPoint(string Label, decimal? Value);

public sealed record ReportChartSeries(string Label, IReadOnlyList<ReportChartPoint> Points);

public record ReportDocumentBlock(string Kind);

public sealed record ReportHeadingBlock(string Text, int Level = 1)
    : ReportDocumentBlock(ReportBlockKinds.Heading);

public sealed record ReportParagraphBlock(string Text)
    : ReportDocumentBlock(ReportBlockKinds.Paragraph);

public sealed record ReportKeyValueBlock(string? Title, IReadOnlyList<ReportKeyValueItem> Items)
    : ReportDocumentBlock(ReportBlockKinds.KeyValue);

public sealed record ReportMetricsBlock(string? Title, IReadOnlyList<ReportMetricItem> Metrics)
    : ReportDocumentBlock(ReportBlockKinds.Metrics);

public sealed record ReportTableBlock(
    string? Title,
    IReadOnlyList<ReportTableColumn> Columns,
    IReadOnlyList<ReportTableRow> Rows,
    int TotalRowCount,
    bool Truncated)
    : ReportDocumentBlock(ReportBlockKinds.Table);

public sealed record ReportImageBlock(string AssetId, string AltText, string? Caption = null)
    : ReportDocumentBlock(ReportBlockKinds.Image);

public sealed record ReportPageBreakBlock()
    : ReportDocumentBlock(ReportBlockKinds.PageBreak);

public sealed record ReportLineageBlock(string Title, IReadOnlyList<ReportLineageEntry> Entries)
    : ReportDocumentBlock(ReportBlockKinds.Lineage);

public sealed record ReportChartBlock(
    string Title,
    string ChartKind,
    IReadOnlyList<ReportChartSeries> Series)
    : ReportDocumentBlock(ReportBlockKinds.Chart);

public sealed record ReportDocumentModel(
    string SchemaVersion,
    ReportDocumentMetadata Metadata,
    IReadOnlyList<ReportDocumentBlock> Sections,
    IReadOnlyList<ReportDocumentAsset> Assets);
