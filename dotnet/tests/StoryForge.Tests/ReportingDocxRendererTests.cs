using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace StoryForge.Tests;

public sealed class ReportingDocxRendererTests
{
    private readonly DocxReportRenderer _renderer = new();

    [Fact]
    public void Docx_renderer_renders_all_supported_blocks_with_fixed_metadata()
    {
        var template = ReportingRendererTestSupport.Template();
        var model = ReportingRendererTestSupport.Model(ReportFormats.Docx, template);

        var first = _renderer.Render(model, ReportingRendererTestSupport.Binding(template));
        var second = _renderer.Render(model, ReportingRendererTestSupport.Binding(template));

        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", first.MediaType);
        Assert.Equal("client-status-report-v2.docx", first.FileName);
        Assert.True(
            first.CanonicalContentDescriptor == second.CanonicalContentDescriptor,
            ReportingRendererTestSupport.PackageDiff(first.Bytes, second.Bytes));
        Assert.Contains($"renderer={DocxReportRenderer.Id}@{DocxReportRenderer.Version}", first.CanonicalContentDescriptor);
        Assert.Contains(first.Warnings, warning => warning.Contains("truncated", StringComparison.Ordinal));
        Assert.Contains(first.Warnings, warning => warning == "Chart 'Trend' rendered as a data table.");
        ReportCompatibilityValidator.ValidateRenderResult(first, _renderer.GetCapabilities());

        using var archive = new ZipArchive(new MemoryStream(first.Bytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(entry => entry.FullName).ToArray();
        Assert.Contains("word/styles.xml", names);
        Assert.Contains("word/document.xml", names);
        Assert.Contains("word/header1.xml", names);
        Assert.Contains("word/footer1.xml", names);
        Assert.Contains(names, name => name.StartsWith("media/", StringComparison.Ordinal)
            || name.StartsWith("word/media/", StringComparison.Ordinal));
        Assert.Contains("docProps/core.xml", names);
        Assert.Contains("docProps/app.xml", names);

        var documentXml = ReadEntry(archive, "word/document.xml");
        Assert.DoesNotContain("fldChar", documentXml, StringComparison.Ordinal);
        Assert.DoesNotContain("instrText", documentXml, StringComparison.Ordinal);
        Assert.DoesNotContain("fldSimple", documentXml, StringComparison.Ordinal);
        Assert.Contains("w:type=\"page\"", documentXml, StringComparison.Ordinal);
        foreach (var relationship in archive.Entries.Where(entry => entry.FullName.EndsWith(".rels", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("TargetMode=\"External\"", ReadEntry(archive, relationship.FullName), StringComparison.Ordinal);
        }

        var core = ReadEntry(archive, "docProps/core.xml");
        Assert.Contains("<dc:title>Client status report</dc:title>", core, StringComparison.Ordinal);
        Assert.Contains("<dc:creator>StoryForge</dc:creator>", core, StringComparison.Ordinal);
        Assert.Contains("2026-12-25T09:30:00Z", core, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12-25T09:30:01Z", core, StringComparison.Ordinal);
        var app = ReadEntry(archive, "docProps/app.xml");
        Assert.Contains("StoryForge Reporting", app, StringComparison.Ordinal);
        Assert.Contains("Acme", app, StringComparison.Ordinal);

        using var stream = new MemoryStream(first.Bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart!;
        var body = main.Document!.Body!;

        var styles = main.StyleDefinitionsPart!.Styles!;
        var styleIds = styles.Elements<Style>().Select(style => style.StyleId?.Value).ToArray();
        Assert.Contains("Normal", styleIds);
        for (var level = 1; level <= 6; level++)
        {
            Assert.Contains($"Heading{level}", styleIds);
        }

        var defaultFonts = styles.Descendants<RunFonts>().First();
        Assert.Equal("Segoe UI", defaultFonts.Ascii!.Value);
        Assert.Equal("Segoe UI", defaultFonts.HighAnsi!.Value);
        var heading1 = Assert.Single(styles.Elements<Style>(), style => style.StyleId?.Value == "Heading1");
        Assert.Equal("112233", heading1.StyleRunProperties!.Color!.Val!.Value);
        Assert.NotNull(heading1.StyleRunProperties.Bold);
        var normal = Assert.Single(styles.Elements<Style>(), style => style.StyleId?.Value == "Normal");
        Assert.Equal("20", normal.StyleRunProperties!.FontSize!.Val!.Value);

        var paragraphs = body.Elements<Paragraph>()
            .Select(paragraph => string.Concat(paragraph.Descendants<Text>().Select(text => text.Text)))
            .ToArray();
        Assert.Contains("Client status report", paragraphs);
        Assert.Contains("Weekly summary", paragraphs);
        Assert.Contains("Acme / Project A", paragraphs);
        Assert.Contains("As of 2026-12-25T09:30:00Z (UTC) | Generated 2026-12-25T09:35:00Z | internal", paragraphs);
        Assert.Contains("Client status", paragraphs);
        Assert.Contains("Status summarySecond line", paragraphs);
        Assert.Contains("Summary", paragraphs);
        Assert.Contains("Metrics", paragraphs);
        Assert.Contains("Work items", paragraphs);
        Assert.Contains("Lineage", paragraphs);
        Assert.Contains("Trend", paragraphs);
        Assert.Contains("Showing 2 of 5 rows (truncated).", paragraphs);
        Assert.Contains("Logo caption", paragraphs);

        var allText = string.Join("\n", body.Descendants<Text>().Select(text => text.Text));
        Assert.Contains("Status", allText, StringComparison.Ordinal);
        Assert.Contains("Active", allText, StringComparison.Ordinal);
        Assert.Contains("Open items", allText, StringComparison.Ordinal);
        Assert.Contains("3 items", allText, StringComparison.Ordinal);
        Assert.Contains("1,234.50", allText, StringComparison.Ordinal);
        Assert.Contains("2026-12-24", allText, StringComparison.Ordinal);
        Assert.Contains("2026-12-24T15:45:00Z", allText, StringComparison.Ordinal);
        Assert.Contains("=HYPERLINK(\"http://evil.example\")", allText, StringComparison.Ordinal);
        Assert.Contains("+SUM(A1:A2)", allText, StringComparison.Ordinal);
        Assert.Contains("(none)", allText, StringComparison.Ordinal);
        Assert.Contains("Resolved from project metadata", allText, StringComparison.Ordinal);
        Assert.Contains("Week 1", allText, StringComparison.Ordinal);

        var tables = body.Descendants<Table>().ToArray();
        Assert.Equal(5, tables.Length);
        var dataTable = Assert.Single(tables, table =>
            table.InnerText.Contains("Acme", StringComparison.Ordinal));
        Assert.Contains(dataTable.Descendants<Shading>(), shading => shading.Fill?.Value == "E5E7EB");
        Assert.Contains(dataTable.Descendants<Text>(), text => text.Text == "Acme");
        Assert.Contains(dataTable.Descendants<Text>(), text => text.Text == "=HYPERLINK(\"http://evil.example\")");

        var descriptions = body.Descendants<DW.DocProperties>()
            .Select(properties => properties.Description?.Value)
            .ToArray();
        Assert.Contains("Company logo", descriptions);

        var header = Assert.Single(main.HeaderParts);
        var headerText = string.Concat(header.Header!.Descendants<Text>().Select(text => text.Text));
        Assert.Contains("Acme header", headerText, StringComparison.Ordinal);
        Assert.NotEmpty(header.ImageParts);
        var footer = Assert.Single(main.FooterParts);
        var footerText = string.Concat(footer.Footer!.Descendants<Text>().Select(text => text.Text));
        Assert.Contains("Confidential footer", footerText, StringComparison.Ordinal);
        Assert.NotEmpty(main.ImageParts);

        var section = Assert.Single(body.Elements<SectionProperties>());
        Assert.Equal(11906U, section.GetFirstChild<PageSize>()!.Width!.Value);
        Assert.Equal(16838U, section.GetFirstChild<PageSize>()!.Height!.Value);
        Assert.Equal(PageOrientationValues.Portrait, section.GetFirstChild<PageSize>()!.Orient!.Value);
        var margin = section.GetFirstChild<PageMargin>()!;
        var expectedMargin = (uint)Math.Round(18m * 56.692913m, MidpointRounding.AwayFromZero);
        Assert.Equal(expectedMargin, margin.Left!.Value);
        Assert.Equal(expectedMargin, margin.Right!.Value);
        Assert.Equal((int)expectedMargin, margin.Top!.Value);
        Assert.Equal((int)expectedMargin, margin.Bottom!.Value);
    }

    [Fact]
    public void Docx_renderer_matches_the_golden_body_content()
    {
        var template = ReportingRendererTestSupport.Template(logoAssetId: null);
        var model = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            [new ReportDocumentAsset("photo", "image/png", "Photo", ReportingRendererTestSupport.PngBytes)],
            [
                new ReportHeadingBlock("Golden heading", 1),
                new ReportParagraphBlock("Golden paragraph"),
                new ReportKeyValueBlock(
                    "Key values",
                    [new ReportKeyValueItem("owner", "Owner", "Finance")]),
                new ReportMetricsBlock(
                    "Metrics",
                    [new ReportMetricItem("total", "Total", "42")]),
                ReportingRendererTestSupport.Table(
                    "Rows",
                    [
                        new ReportTableColumn("name", "Name", ReportValueTypes.Text),
                        new ReportTableColumn("amount", "Amount", ReportValueTypes.Number, Format: "0.00"),
                    ],
                    [
                        new ReportTableRow(
                        [
                            new ReportValue(ReportValueTypes.Text, Text: "Alpha"),
                            new ReportValue(ReportValueTypes.Number, Number: 12.5m),
                        ]),
                    ]),
                new ReportImageBlock("photo", "Photo", "Photo caption"),
                new ReportPageBreakBlock(),
                new ReportLineageBlock(
                    "Lineage",
                    [new ReportLineageEntry("project", "proj_1", null, "Project", "Detail")]),
            ]);

        var result = _renderer.Render(model, ReportingRendererTestSupport.Binding(template));
        var actual = GoldenContent(result.Bytes);

        Assert.Equal(
            string.Join(
                Environment.NewLine,
                [
                    "P:Client status report",
                    "P:Weekly summary",
                    "P:Acme / Project A",
                    "P:As of 2026-12-25T09:30:00Z (UTC) | Generated 2026-12-25T09:35:00Z | internal",
                    "P:Golden heading",
                    "P:Golden paragraph",
                    "P:Key values",
                    "T:Owner|Finance",
                    "P:",
                    "P:Metrics",
                    "T:Metric|Value",
                    "T:Total|42",
                    "P:",
                    "P:Rows",
                    "T:Name|Amount",
                    "T:Alpha|12.50",
                    "P:",
                    "P:",
                    "P:Photo caption",
                    "P:",
                    "P:Lineage",
                    "T:Source type|Source ID|Source version|Label|Detail",
                    "T:project|proj_1|(none)|Project|Detail",
                    "P:",
                ]),
            actual);

        using var stream = new MemoryStream(result.Bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart!;
        var header = Assert.Single(main.HeaderParts);
        Assert.Contains(
            "Acme header",
            string.Concat(header.Header!.Descendants<Text>().Select(text => text.Text)),
            StringComparison.Ordinal);
        var footer = Assert.Single(main.FooterParts);
        Assert.Contains(
            "Confidential footer",
            string.Concat(footer.Footer!.Descendants<Text>().Select(text => text.Text)),
            StringComparison.Ordinal);
        var bodyXml = main.Document!.OuterXml;
        Assert.Contains("w:type=\"page\"", bodyXml, StringComparison.Ordinal);
        Assert.Contains("descr=\"Photo\"", bodyXml, StringComparison.Ordinal);
    }

    [Fact]
    public void Docx_renderer_applies_landscape_letter_page_settings()
    {
        var template = ReportingRendererTestSupport.Template(
            logoAssetId: null,
            pageSize: ReportPageSizes.Letter,
            orientation: ReportOrientations.Landscape);
        var model = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            [],
            [new ReportHeadingBlock("Landscape", 1)]);

        var result = _renderer.Render(model, ReportingRendererTestSupport.Binding(template));
        using var stream = new MemoryStream(result.Bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var section = document.MainDocumentPart!.Document!.Body!
            .Elements<SectionProperties>()
            .Single();

        var pageSize = section.GetFirstChild<PageSize>()!;
        Assert.Equal(15840U, pageSize.Width!.Value);
        Assert.Equal(12240U, pageSize.Height!.Value);
        Assert.Equal(PageOrientationValues.Landscape, pageSize.Orient!.Value);
    }

    [Fact]
    public void Docx_renderer_rejects_invalid_models_assets_and_unsupported_blocks()
    {
        var template = ReportingRendererTestSupport.Template();
        var binding = ReportingRendererTestSupport.Binding(template);

        var invalidModel = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            sections: []);
        Assert.Equal("report.document.invalid", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(invalidModel, binding)).Code);

        var disallowedTemplate = ReportingRendererTestSupport.Template(
            allowedBlocks: [ReportBlockKinds.Heading]);
        var disallowed = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            disallowedTemplate,
            [new ReportDocumentAsset("logo", "image/png", "Company logo", ReportingRendererTestSupport.PngBytes)],
            [new ReportHeadingBlock("Title"), new ReportParagraphBlock("Not allowed")]);
        Assert.Equal("report.template.block-not-allowed", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(disallowed, ReportingRendererTestSupport.Binding(disallowedTemplate))).Code);

        var wrongFormat = ReportingRendererTestSupport.Model(ReportFormats.Xlsx, template);
        Assert.Equal("report.renderer.unsupported-format", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(wrongFormat, binding)).Code);

        var badImage = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            [new ReportDocumentAsset("logo", "image/png", "Company logo", [1, 2, 3])]);
        Assert.Equal("report.renderer.invalid-image", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(badImage, binding)).Code);

        var webpImage = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            [new ReportDocumentAsset("logo", "image/webp", "Company logo", [1, 2, 3])]);
        Assert.Equal("report.renderer.unsupported-media", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(webpImage, binding)).Code);

        var jpegTemplate = ReportingRendererTestSupport.Template(logoAssetId: "photo");
        var jpegModel = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            jpegTemplate,
            [new ReportDocumentAsset("photo", "image/jpeg", "Photo", ReportingRendererTestSupport.JpegBytes)],
            [new ReportImageBlock("photo", "Photo")]);
        var jpegResult = _renderer.Render(jpegModel, ReportingRendererTestSupport.Binding(jpegTemplate));
        Assert.NotEmpty(jpegResult.Bytes);

        var missingLogoTemplate = ReportingRendererTestSupport.Template(logoAssetId: "missing_logo");
        var missingLogo = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            missingLogoTemplate);
        Assert.Equal("report.renderer.asset-missing", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(missingLogo, ReportingRendererTestSupport.Binding(missingLogoTemplate))).Code);

        var badFormat = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            sections:
            [
                ReportingRendererTestSupport.Table(
                    "Rows",
                    [new ReportTableColumn("name", "Name", ReportValueTypes.Text, Format: "0.00")],
                    [new ReportTableRow([new ReportValue(ReportValueTypes.Text, Text: "Alpha")])]),
            ]);
        Assert.Equal("report.renderer.invalid-format", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(badFormat, binding)).Code);

        var manyRows = Enumerable
            .Range(0, ReportingLimits.MaxRowsPerTable + 1)
            .Select(index => new ReportTableRow(
                [new ReportValue(ReportValueTypes.Text, Text: $"Row {index}")]))
            .ToArray();
        var tooManyRows = ReportingRendererTestSupport.Model(
            ReportFormats.Docx,
            template,
            sections:
            [
                ReportingRendererTestSupport.Table(
                    "Rows",
                    [new ReportTableColumn("name", "Name", ReportValueTypes.Text)],
                    manyRows),
            ]);
        Assert.Equal("report.limit.exceeded", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(tooManyRows, binding)).Code);

        var oversized = new RenderResult(
            new byte[ReportingLimits.MaxOutputBytes + 1],
            ReportFormats.MediaType(ReportFormats.Docx)!,
            "report.docx",
            [],
            "sha256:test");
        Assert.Equal("report.limit.exceeded", Assert.Throws<ReportingValidationException>(() =>
            ReportCompatibilityValidator.ValidateRenderResult(
                oversized,
                _renderer.GetCapabilities())).Code);
    }

    [Fact]
    public void Docx_renderer_declares_capabilities_and_has_no_store_network_or_file_access()
    {
        var capabilities = _renderer.GetCapabilities();
        ReportCompatibilityValidator.ValidateCapabilities(capabilities);
        Assert.Equal(DocxReportRenderer.Id, capabilities.RendererId);
        Assert.Equal(DocxReportRenderer.Version, capabilities.RendererVersion);
        Assert.Equal(ReportFormats.Docx, capabilities.Format);
        Assert.Equal(ReportBlockKinds.All, capabilities.SupportedBlocks);

        RendererSourceAudit.AssertNoForbiddenReferences();
    }

    private static string GoldenContent(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart!.Document!.Body!;
        var lines = new List<string>();
        foreach (var element in body.ChildElements)
        {
            if (element is Paragraph paragraph)
            {
                lines.Add($"P:{string.Concat(paragraph.Descendants<Text>().Select(text => text.Text))}");
            }
            else if (element is Table table)
            {
                foreach (var row in table.Elements<TableRow>())
                {
                    lines.Add($"T:{string.Join("|", row.Elements<TableCell>().Select(cell => string.Concat(cell.Descendants<Text>().Select(text => text.Text))))}");
                }
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string ReadEntry(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        return reader.ReadToEnd();
    }
}
