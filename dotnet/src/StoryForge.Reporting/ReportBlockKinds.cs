namespace StoryForge.Reporting;

public static class ReportBlockKinds
{
    public const string Heading = "heading";
    public const string Paragraph = "paragraph";
    public const string KeyValue = "key_value";
    public const string Metrics = "metrics";
    public const string Table = "table";
    public const string Image = "image";
    public const string PageBreak = "page_break";
    public const string Lineage = "lineage";
    public const string Chart = "chart";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(
        [Heading, Paragraph, KeyValue, Metrics, Table, Image, PageBreak, Lineage, Chart],
        StringComparer.Ordinal);

    public static bool IsKnown(string? kind) =>
        kind is not null && All.Contains(kind);
}
