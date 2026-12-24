namespace StoryForge.Reporting;

public sealed record ReportPageSettings(
    string PageSize = ReportPageSizes.A4,
    string Orientation = ReportOrientations.Portrait,
    decimal MarginTopMm = 18,
    decimal MarginRightMm = 18,
    decimal MarginBottomMm = 18,
    decimal MarginLeftMm = 18);

public sealed record ReportTypography(
    IReadOnlyList<string> FontFamilies,
    decimal BaseFontSizePt = 10,
    IReadOnlyDictionary<string, string>? Colors = null);

public sealed record ReportTemplate(
    string SchemaVersion,
    string OrganizationId,
    string TemplateKey,
    int Version,
    string Status,
    string Title,
    ReportPageSettings Page,
    ReportTypography Typography,
    string? HeaderText,
    string? FooterText,
    string? LogoAssetId,
    IReadOnlyList<string> AllowedBlocks);

public sealed record ReportTemplateBinding(
    string TemplateKey,
    int Version,
    ReportTemplate Template);
