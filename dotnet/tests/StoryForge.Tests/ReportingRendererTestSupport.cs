using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.Tests;

internal static class ReportingRendererTestSupport
{
    public static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 30, 0, TimeSpan.Zero);

    public static readonly byte[] PngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    public static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9];

    public static ReportTemplate Template(
        string? headerText = "Acme header",
        string? footerText = "Confidential footer",
        string? logoAssetId = "logo",
        string pageSize = ReportPageSizes.A4,
        string orientation = ReportOrientations.Portrait,
        IReadOnlyList<string>? allowedBlocks = null) =>
        new(
            ReportingSchemaVersions.Template,
            "org_a",
            "default-project",
            1,
            ReportDefinitionStatuses.Published,
            "Default project template",
            new ReportPageSettings(
                pageSize,
                orientation,
                MarginTopMm: 18,
                MarginRightMm: 18,
                MarginBottomMm: 18,
                MarginLeftMm: 18),
            new ReportTypography(
                ["Segoe UI", "Arial", "sans-serif"],
                10,
                new Dictionary<string, string> { ["primary"] = "#112233" }),
            HeaderText: headerText,
            FooterText: footerText,
            LogoAssetId: logoAssetId,
            AllowedBlocks: allowedBlocks ?? ReportBlockKinds.All.ToArray());

    public static ReportTemplateBinding Binding(ReportTemplate template) =>
        new(template.TemplateKey, template.Version, template);

    public static ReportDocumentModel Model(
        string format,
        ReportTemplate? template = null,
        IReadOnlyList<ReportDocumentAsset>? assets = null,
        IReadOnlyList<ReportDocumentBlock>? sections = null)
    {
        template ??= Template();
        var rendererId = format switch
        {
            ReportFormats.Docx => DocxReportRenderer.Id,
            ReportFormats.Pdf => PdfReportRenderer.Id,
            _ => XlsxReportRenderer.Id,
        };
        var rendererVersion = format switch
        {
            ReportFormats.Docx => DocxReportRenderer.Version,
            ReportFormats.Pdf => PdfReportRenderer.Version,
            _ => XlsxReportRenderer.Version,
        };
        return new ReportDocumentModel(
            ReportingSchemaVersions.DocumentModel,
            new ReportDocumentMetadata(
                "Client status report",
                "Weekly summary",
                "Acme",
                "Project A",
                Now.AddMinutes(5),
                Now,
                "UTC",
                "en-US",
                "client-status-report",
                2,
                template.TemplateKey,
                template.Version,
                rendererId,
                rendererVersion,
                format,
                ReportSensitivities.Internal),
            sections ?? Sections(),
            assets ?? [new ReportDocumentAsset("logo", "image/png", "Company logo", PngBytes)]);
    }

    public static ReportDocumentBlock[] Sections()
    {
        var due = new ReportValue(ReportValueTypes.Date, Timestamp: new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero));
        var updated = new ReportValue(
            ReportValueTypes.DateTime,
            Timestamp: new DateTimeOffset(2026, 12, 24, 15, 45, 0, TimeSpan.Zero));
        return
        [
            new ReportHeadingBlock("Client status", 1),
            new ReportParagraphBlock("Status summary\nSecond line"),
            new ReportKeyValueBlock(
                "Summary",
                [new ReportKeyValueItem("status", "Status", "Active")]),
            new ReportMetricsBlock(
                "Metrics",
                [
                    new ReportMetricItem("open", "Open items", "3", "items"),
                    new ReportMetricItem("rate", "Completion", "75", "%"),
                ]),
            Table(
                "Work items",
                [
                    new ReportTableColumn("name", "Name", ReportValueTypes.Text),
                    new ReportTableColumn("amount", "Amount", ReportValueTypes.Number, Format: "#,##0.00"),
                    new ReportTableColumn("count", "Count", ReportValueTypes.Integer, Format: "0"),
                    new ReportTableColumn("due", "Due", ReportValueTypes.Date),
                    new ReportTableColumn("updated", "Updated", ReportValueTypes.DateTime, Format: "iso"),
                    new ReportTableColumn("flag", "Flag", ReportValueTypes.Boolean),
                    new ReportTableColumn("note", "Note", ReportValueTypes.Text),
                ],
                [
                    new ReportTableRow(
                    [
                        new ReportValue(ReportValueTypes.Text, Text: "Acme"),
                        new ReportValue(ReportValueTypes.Number, Number: 1234.5m),
                        new ReportValue(ReportValueTypes.Integer, Number: 3m),
                        due,
                        updated,
                        new ReportValue(ReportValueTypes.Boolean, Boolean: true),
                        new ReportValue(ReportValueTypes.Text, Text: "=HYPERLINK(\"http://evil.example\")"),
                    ]),
                    new ReportTableRow(
                    [
                        new ReportValue(ReportValueTypes.Text, Text: "Globex"),
                        new ReportValue(ReportValueTypes.Number, Number: 0m),
                        new ReportValue(ReportValueTypes.Integer, Number: 0m),
                        new ReportValue(ReportValueTypes.Null),
                        new ReportValue(ReportValueTypes.Null),
                        new ReportValue(ReportValueTypes.Boolean, Boolean: false),
                        new ReportValue(ReportValueTypes.Text, Text: "+SUM(A1:A2)"),
                    ]),
                ],
                totalRowCount: 5,
                truncated: true),
            new ReportImageBlock("logo", "Company logo", "Logo caption"),
            new ReportPageBreakBlock(),
            new ReportLineageBlock(
                "Lineage",
                [
                    new ReportLineageEntry(
                        "project",
                        "proj_1",
                        "v3",
                        "Project",
                        "Resolved from project metadata"),
                ]),
            new ReportChartBlock(
                "Trend",
                ReportChartKinds.Bar,
                [
                    new ReportChartSeries(
                        "Open",
                        [
                            new ReportChartPoint("Week 1", 2m),
                            new ReportChartPoint("Week 2", null),
                        ]),
                ]),
        ];
    }

    public static string PackageDiff(byte[] first, byte[] second)
    {
        using var firstArchive = new System.IO.Compression.ZipArchive(
            new MemoryStream(first),
            System.IO.Compression.ZipArchiveMode.Read);
        using var secondArchive = new System.IO.Compression.ZipArchive(
            new MemoryStream(second),
            System.IO.Compression.ZipArchiveMode.Read);
        var firstEntries = firstArchive.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
        var secondEntries = secondArchive.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var name in firstEntries.Keys.Union(secondEntries.Keys).OrderBy(value => value, StringComparer.Ordinal))
        {
            if (!firstEntries.TryGetValue(name, out var left))
            {
                lines.Add($"only second: {name}");
                continue;
            }

            if (!secondEntries.TryGetValue(name, out var right))
            {
                lines.Add($"only first: {name}");
                continue;
            }

            using var leftStream = left.Open();
            using var rightStream = right.Open();
            using var leftBuffer = new MemoryStream();
            using var rightBuffer = new MemoryStream();
            leftStream.CopyTo(leftBuffer);
            rightStream.CopyTo(rightBuffer);
            var leftBytes = leftBuffer.ToArray();
            var rightBytes = rightBuffer.ToArray();
            if (!leftBytes.SequenceEqual(rightBytes))
            {
                var length = Math.Min(leftBytes.Length, rightBytes.Length);
                var index = 0;
                while (index < length && leftBytes[index] == rightBytes[index])
                {
                    index++;
                }

                var leftText = System.Text.Encoding.UTF8.GetString(leftBytes.Take(Math.Min(leftBytes.Length, index + 120)).ToArray());
                var rightText = System.Text.Encoding.UTF8.GetString(rightBytes.Take(Math.Min(rightBytes.Length, index + 120)).ToArray());
                lines.Add($"diff {name} at {index}: first='{leftText}' second='{rightText}'");
            }
        }

        return lines.Count == 0 ? "no entry differences" : string.Join("\n", lines);
    }

    public static ReportTableBlock Table(
        string title,
        IReadOnlyList<ReportTableColumn> columns,
        IReadOnlyList<ReportTableRow> rows,
        int? totalRowCount = null,
        bool truncated = false) =>
        new(
            title,
            columns,
            rows,
            totalRowCount ?? rows.Count,
            truncated);
}
