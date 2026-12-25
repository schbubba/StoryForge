using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.Tests;

public sealed class ReportingXlsxRendererTests
{
    private readonly XlsxReportRenderer _renderer = new();

    [Fact]
    public void Xlsx_renderer_renders_all_supported_blocks_with_fixed_metadata()
    {
        var template = ReportingRendererTestSupport.Template();
        var model = ReportingRendererTestSupport.Model(ReportFormats.Xlsx, template);

        var first = _renderer.Render(model, ReportingRendererTestSupport.Binding(template));
        var second = _renderer.Render(model, ReportingRendererTestSupport.Binding(template));

        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", first.MediaType);
        Assert.Equal("client-status-report-v2.xlsx", first.FileName);
        Assert.True(
            first.CanonicalContentDescriptor == second.CanonicalContentDescriptor,
            ReportingRendererTestSupport.PackageDiff(first.Bytes, second.Bytes));
        Assert.Contains($"renderer={XlsxReportRenderer.Id}@{XlsxReportRenderer.Version}", first.CanonicalContentDescriptor);
        Assert.Contains(first.Warnings, warning => warning.Contains("truncated", StringComparison.Ordinal));
        Assert.Contains(first.Warnings, warning => warning == "Chart 'Trend' rendered as a data table.");
        ReportCompatibilityValidator.ValidateRenderResult(first, _renderer.GetCapabilities());

        using var archive = new ZipArchive(new MemoryStream(first.Bytes), ZipArchiveMode.Read);
        Assert.Contains(archive.Entries, entry => entry.FullName.StartsWith("xl/media/", StringComparison.Ordinal));
        var coreEntry = Assert.Single(
            archive.Entries,
            entry => entry.FullName.StartsWith(
                "package/services/metadata/core-properties/",
                StringComparison.Ordinal));
        Assert.Equal("package/services/metadata/core-properties/core.psmdcp", coreEntry.FullName);
        using var coreReader = new StreamReader(coreEntry.Open());
        var coreXml = coreReader.ReadToEnd();
        Assert.Contains("2026-12-25T09:30:00.0000000Z", coreXml, StringComparison.Ordinal);
        Assert.Contains("Client status report", coreXml, StringComparison.Ordinal);
        var workbookXml = ReadEntry(archive, "xl/workbook.xml");
        Assert.Contains("Report", workbookXml, StringComparison.Ordinal);
        var sheetXml = ReadEntry(archive, "xl/worksheets/sheet1.xml");
        Assert.Contains("Acme header", sheetXml, StringComparison.Ordinal);
        Assert.Contains("Confidential footer", sheetXml, StringComparison.Ordinal);

        using var workbook = new XLWorkbook(new MemoryStream(first.Bytes));
        Assert.Equal("Client status report", workbook.Properties.Title);
        Assert.Equal("StoryForge", workbook.Properties.Author);
        Assert.Equal(
            ReportingRendererTestSupport.Now.UtcDateTime,
            workbook.Properties.Created.ToUniversalTime());
        Assert.Equal(
            ReportingRendererTestSupport.Now.UtcDateTime,
            workbook.Properties.Modified.ToUniversalTime());

        var sheet = workbook.Worksheet("Report");
        var cells = sheet.CellsUsed().ToArray();
        Assert.Contains(cells, cell => cell.GetString() == "Client status");
        Assert.Contains(cells, cell => cell.GetString() == "Status summary\nSecond line");
        Assert.Contains(cells, cell => cell.GetString() == "Status");
        Assert.Contains(cells, cell => cell.GetString() == "Active");
        Assert.Contains(cells, cell => cell.GetString() == "Open items");
        Assert.Contains(cells, cell => cell.GetString() == "3 items");
        Assert.Contains(cells, cell => cell.GetString() == "Completion");
        Assert.Contains(cells, cell => cell.GetString() == "75 %");
        Assert.Contains(cells, cell => cell.GetString() == "Work items");
        Assert.Contains(cells, cell => cell.GetString() == "Company logo: Logo caption");
        Assert.Contains(cells, cell => cell.GetString() == "Lineage");
        Assert.Contains(cells, cell => cell.GetString() == "Resolved from project metadata");
        Assert.Contains(cells, cell => cell.GetString() == "Trend");
        Assert.Contains(cells, cell => cell.GetString() == "Week 1");
        Assert.Contains(cells, cell => cell.GetString() == "Showing 2 of 5 rows (truncated).");

        Assert.All(cells, cell => Assert.False(cell.HasFormula));
        var formulaLike = Assert.Single(cells, cell => cell.GetString() == "=HYPERLINK(\"http://evil.example\")");
        Assert.False(formulaLike.HasFormula);
        var plusLike = Assert.Single(cells, cell => cell.GetString() == "+SUM(A1:A2)");
        Assert.False(plusLike.HasFormula);

        var amount = Assert.Single(cells, cell => cell.DataType == XLDataType.Number && cell.GetDouble() == 1234.5d);
        Assert.Equal("1,234.50", amount.GetFormattedString());
        Assert.Equal("#,##0.00", amount.Style.NumberFormat.Format);
        var count = Assert.Single(cells, cell => cell.DataType == XLDataType.Number && cell.GetDouble() == 3d);
        Assert.Equal("0", count.Style.NumberFormat.Format);
        var due = Assert.Single(cells, cell => cell.DataType == XLDataType.DateTime && cell.GetFormattedString() == "2026-12-24");
        Assert.Equal("yyyy-mm-dd", due.Style.NumberFormat.Format);
        var updated = Assert.Single(cells, cell => cell.DataType == XLDataType.DateTime && cell.GetFormattedString() == "2026-12-24 15:45:00");
        Assert.Equal("yyyy-mm-dd hh:mm:ss", updated.Style.NumberFormat.Format);
        Assert.Contains(cells, cell => cell.DataType == XLDataType.Boolean && cell.GetBoolean());
        Assert.Contains(cells, cell => cell.DataType == XLDataType.Boolean && !cell.GetBoolean());
        Assert.True(cells.Count(cell => cell.GetString() == "(none)") >= 2);

        Assert.Equal(XLPageOrientation.Portrait, sheet.PageSetup.PageOrientation);
        Assert.Equal(XLPaperSize.A4Paper, sheet.PageSetup.PaperSize);
        Assert.Equal(18d / 25.4d, sheet.PageSetup.Margins.Left, 3);
        Assert.Equal(18d / 25.4d, sheet.PageSetup.Margins.Top, 3);
        Assert.Single(sheet.PageSetup.RowBreaks);
    }

    [Fact]
    public void Xlsx_renderer_matches_the_golden_cell_content()
    {
        var template = ReportingRendererTestSupport.Template(logoAssetId: null);
        var model = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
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
                    "A1|Client status report",
                    "A2|Weekly summary",
                    "A3|Acme / Project A",
                    "A4|As of 2026-12-25T09:30:00Z (UTC) | Generated 2026-12-25T09:35:00Z | internal",
                    "A6|Golden heading",
                    "A7|Golden paragraph",
                    "A9|Key values",
                    "A10|Owner",
                    "B10|Finance",
                    "A12|Metrics",
                    "A13|Metric",
                    "B13|Value",
                    "A14|Total",
                    "B14|42",
                    "A16|Rows",
                    "A17|Name",
                    "B17|Amount",
                    "A18|Alpha",
                    "B18|12.5",
                    "A32|Photo: Photo caption",
                    "A34|Lineage",
                    "A35|Source type",
                    "B35|Source ID",
                    "C35|Source version",
                    "D35|Label",
                    "E35|Detail",
                    "A36|project",
                    "B36|proj_1",
                    "C36|",
                    "D36|Project",
                    "E36|Detail",
                ]),
            actual);

        using var archive = new ZipArchive(new MemoryStream(result.Bytes), ZipArchiveMode.Read);
        var sheetXml = ReadEntry(archive, "xl/worksheets/sheet1.xml");
        Assert.Contains("Acme header", sheetXml, StringComparison.Ordinal);
        Assert.Contains("Confidential footer", sheetXml, StringComparison.Ordinal);
        var drawingXml = ReadEntry(archive, "xl/drawings/drawing1.xml");
        Assert.Contains("descr=\"Photo\"", drawingXml, StringComparison.Ordinal);
        using var workbook = new XLWorkbook(new MemoryStream(result.Bytes));
        Assert.Single(workbook.Worksheet("Report").PageSetup.RowBreaks);
    }

    [Fact]
    public void Xlsx_renderer_rejects_invalid_models_assets_and_unsupported_blocks()
    {
        var template = ReportingRendererTestSupport.Template();
        var binding = ReportingRendererTestSupport.Binding(template);

        var invalidModel = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            template,
            sections: []);
        Assert.Equal("report.document.invalid", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(invalidModel, binding)).Code);

        var disallowedTemplate = ReportingRendererTestSupport.Template(
            allowedBlocks: [ReportBlockKinds.Heading]);
        var disallowed = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            disallowedTemplate,
            [new ReportDocumentAsset("logo", "image/png", "Company logo", ReportingRendererTestSupport.PngBytes)],
            [new ReportHeadingBlock("Title"), new ReportParagraphBlock("Not allowed")]);
        Assert.Equal("report.template.block-not-allowed", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(disallowed, ReportingRendererTestSupport.Binding(disallowedTemplate))).Code);

        var wrongFormat = ReportingRendererTestSupport.Model(ReportFormats.Docx, template);
        Assert.Equal("report.renderer.unsupported-format", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(wrongFormat, binding)).Code);

        var badImage = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            template,
            [new ReportDocumentAsset("logo", "image/png", "Company logo", [1, 2, 3])]);
        Assert.Equal("report.renderer.invalid-image", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(badImage, binding)).Code);

        var truncatedPng = ReportingRendererTestSupport.PngBytes[..^4];
        var truncatedImage = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            template,
            [new ReportDocumentAsset("logo", "image/png", "Company logo", truncatedPng)]);
        Assert.Equal("report.renderer.invalid-image", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(truncatedImage, binding)).Code);

        var ampTemplate = ReportingRendererTestSupport.Template(
            headerText: "Acme & Co",
            footerText: "R&D",
            logoAssetId: null);
        var ampModel = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            ampTemplate,
            [],
            [new ReportHeadingBlock("Ampersand")]);
        var ampResult = _renderer.Render(ampModel, ReportingRendererTestSupport.Binding(ampTemplate));
        using (var ampArchive = new ZipArchive(new MemoryStream(ampResult.Bytes), ZipArchiveMode.Read))
        {
            var ampSheet = ReadEntry(ampArchive, "xl/worksheets/sheet1.xml");
            Assert.Contains("Acme &amp;&amp; Co", ampSheet, StringComparison.Ordinal);
            Assert.Contains("R&amp;&amp;D", ampSheet, StringComparison.Ordinal);
        }

        var webpImage = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            template,
            [new ReportDocumentAsset("logo", "image/webp", "Company logo", [1, 2, 3])]);
        Assert.Equal("report.renderer.unsupported-media", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(webpImage, binding)).Code);

        var missingLogoTemplate = ReportingRendererTestSupport.Template(logoAssetId: "missing_logo");
        var missingLogo = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            missingLogoTemplate);
        Assert.Equal("report.renderer.asset-missing", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(missingLogo, ReportingRendererTestSupport.Binding(missingLogoTemplate))).Code);

        var badFormat = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
            template,
            sections:
            [
                ReportingRendererTestSupport.Table(
                    "Rows",
                    [new ReportTableColumn("amount", "Amount", ReportValueTypes.Number, Format: "0.0000000")],
                    [new ReportTableRow([new ReportValue(ReportValueTypes.Number, Number: 1m)])]),
            ]);
        Assert.Equal("report.renderer.invalid-format", Assert.Throws<ReportingValidationException>(() =>
            _renderer.Render(badFormat, binding)).Code);

        var manyRows = Enumerable
            .Range(0, ReportingLimits.MaxRowsPerTable + 1)
            .Select(index => new ReportTableRow(
                [new ReportValue(ReportValueTypes.Text, Text: $"Row {index}")]))
            .ToArray();
        var tooManyRows = ReportingRendererTestSupport.Model(
            ReportFormats.Xlsx,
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
    }

    [Fact]
    public void Xlsx_renderer_declares_capabilities_and_has_no_store_network_or_file_access()
    {
        var capabilities = _renderer.GetCapabilities();
        ReportCompatibilityValidator.ValidateCapabilities(capabilities);
        Assert.Equal(XlsxReportRenderer.Id, capabilities.RendererId);
        Assert.Equal(XlsxReportRenderer.Version, capabilities.RendererVersion);
        Assert.Equal(ReportFormats.Xlsx, capabilities.Format);
        Assert.Equal(ReportBlockKinds.All, capabilities.SupportedBlocks);

        var defaults = ReportRendererDefaults.Create();
        var xlsxDefault = Assert.Single(defaults, item => item.Format == ReportFormats.Xlsx);
        Assert.Equal(capabilities.RendererId, xlsxDefault.RendererId);
        Assert.Equal(capabilities.RendererVersion, xlsxDefault.RendererVersion);
        Assert.True(capabilities.SupportedBlocks.SetEquals(xlsxDefault.SupportedBlocks));
        var docxDefault = Assert.Single(defaults, item => item.Format == ReportFormats.Docx);
        Assert.Equal(DocxReportRenderer.Version, docxDefault.RendererVersion);

        RendererSourceAudit.AssertNoForbiddenReferences();
    }

    private static string GoldenContent(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var sheetXml = XDocument.Parse(ReadEntry(archive, "xl/worksheets/sheet1.xml"));
        var shared = archive.Entries.Any(entry => entry.FullName == "xl/sharedStrings.xml")
            ? XDocument.Parse(ReadEntry(archive, "xl/sharedStrings.xml"))
            : null;
        var strings = shared is null
            ? []
            : shared
                .Descendants()
                .Where(element => element.Name.LocalName == "si")
                .Select(element => string.Concat(
                    element.Descendants()
                        .Where(child => child.Name.LocalName == "t")
                        .Select(child => child.Value)))
                .ToArray();
        var lines = new List<string>();
        foreach (var row in sheetXml
                     .Descendants()
                     .Where(element => element.Name.LocalName == "row")
                     .OrderBy(element => int.Parse(element.Attribute("r")!.Value)))
        {
            foreach (var cell in row.Elements().Where(element => element.Name.LocalName == "c"))
            {
                var reference = cell.Attribute("r")!.Value;
                var type = cell.Attribute("t")?.Value;
                var value = cell.Elements().FirstOrDefault(element => element.Name.LocalName == "v")?.Value
                    ?? string.Concat(cell.Descendants()
                        .Where(element => element.Name.LocalName == "t")
                        .Select(element => element.Value));
                if (type == "s")
                {
                    value = strings[int.Parse(value!)];
                }
                else if (type == "b")
                {
                    value = value == "1" ? "true" : "false";
                }

                lines.Add($"{reference}|{value}");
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

internal static class RendererSourceAudit
{
    public static void AssertNoForbiddenReferences()
    {
        var root = RepositoryRoot();
        var directory = Path.Combine(root, "dotnet", "src", "StoryForge.Reporting", "Renderers");
        var files = Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        string[] forbidden =
        [
            "Microsoft.Data.Sqlite",
            "SqliteConnection",
            "System.Net",
            "HttpClient",
            "HttpWebRequest",
            "File.Read",
            "File.Write",
            "FileStream",
            "new FileInfo",
            "Directory.Get",
            "StoryForge.Operations",
            "StoryForge.Conductor",
        ];
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                Assert.DoesNotContain(token, text, StringComparison.Ordinal);
            }
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
