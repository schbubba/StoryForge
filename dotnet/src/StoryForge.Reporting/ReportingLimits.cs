namespace StoryForge.Reporting;

/// <summary>Approved first-slice Reporting caps from the D2 decision record.</summary>
public static class ReportingLimits
{
    public const int DefaultRowLimit = 1000;
    public const int MaxRowsPerTable = 5000;
    public const int MaxSections = 50;
    public const int MaxTableColumns = 50;
    public const int MaxParameters = 50;
    public const int MaxBindings = 50;
    public const int MaxMetrics = 20;
    public const int MaxTemplateFonts = 8;
    public const int MaxTemplateColors = 32;
    public const int MaxTitleLength = 200;
    public const int MaxTextLength = 20_000;
    public const long MaxSnapshotBytes = 16L * 1024 * 1024;
    public const int MaxOutputBytes = 25 * 1024 * 1024;
    public const int MaxAssets = 20;
    public const int MaxAssetBytes = 5 * 1024 * 1024;
    public const int SnapshotRetentionDays = 30;
    public const int RenderTimeoutSeconds = 60;
    public const long MaxPdfWorkerMemoryBytes = 768L * 1024 * 1024;
    public const int MaxVersion = 1_000_000;
}

/// <summary>Configured Reporting limits. Values may not exceed the approved global caps.</summary>
public sealed record ReportLimits(
    int DefaultRowLimit = ReportingLimits.DefaultRowLimit,
    int MaxRowsPerTable = ReportingLimits.MaxRowsPerTable,
    int MaxSections = ReportingLimits.MaxSections,
    long MaxSnapshotBytes = ReportingLimits.MaxSnapshotBytes,
    int MaxOutputBytes = ReportingLimits.MaxOutputBytes,
    int MaxAssets = ReportingLimits.MaxAssets,
    int MaxAssetBytes = ReportingLimits.MaxAssetBytes,
    int SnapshotRetentionDays = ReportingLimits.SnapshotRetentionDays,
    int RenderTimeoutSeconds = ReportingLimits.RenderTimeoutSeconds)
{
    public static ReportLimits Default { get; } = new();
}
