using ClosedXML.Excel;
using ClosedXML.Excel.Drawings;

namespace StoryForge.Reporting.Renderers;

/// <summary>
/// ClosedXML adapter for XLSX reports. The renderer receives only the
/// canonical model and template binding; it performs no data access, network
/// access or permission checks and never writes user values as formulas.
/// </summary>
public sealed class XlsxReportRenderer : IReportRenderer
{
    public const string Id = "xlsx.closedxml";
    public const string Version = "1.0.0+closedxml.0.105.1";
    public const string LibraryId = "ClosedXML";
    public const string LibraryVersion = "0.105.1";

    private const string HeaderFill = "E5E7EB";
    private const string BorderColor = "BFBFBF";
    private const string MutedColor = "6B7280";

    private static readonly IReadOnlySet<string> Blocks =
        new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal);

    public string RendererId => Id;

    public string RendererVersion => Version;

    public string Format => ReportFormats.Xlsx;

    public IReadOnlySet<string> SupportedBlocks => Blocks;

    public RenderResult Render(ReportDocumentModel model, ReportTemplateBinding template)
    {
        ReportRenderSupport.ValidateDocument(model, template, this);
        try
        {
            var warnings = new List<string>();
            var pictureDescriptions = new List<string>();
            using var workbook = new XLWorkbook();
            ConfigureWorkbook(workbook, model.Metadata);
            var worksheet = workbook.Worksheets.Add("Report");
            ConfigurePage(worksheet, template.Template);
            ConfigureColumns(worksheet, model);

            var font = ReportRenderSupport.PrimaryFont(template.Template);
            var size = (double)template.Template.Typography.BaseFontSizePt;
            var primary = ReportRenderSupport.Color(template.Template, "primary", "1F2937");
            var context = new XlsxContext(
                worksheet,
                template.Template,
                model,
                font,
                size,
                primary,
                warnings,
                pictureDescriptions);
            var row = 1;
            if (!string.IsNullOrWhiteSpace(template.Template.LogoAssetId))
            {
                var logo = ReportRenderSupport.RequireAsset(
                    model,
                    template.Template.LogoAssetId!,
                    "template logoAssetId");
                WritePicture(context, ref row, logo, logo.Asset.AltText, 120, 60);
            }

            WriteDocumentHeader(context, ref row);
            foreach (var section in model.Sections)
            {
                switch (section)
                {
                    case ReportHeadingBlock heading:
                        WriteHeading(context, ref row, heading);
                        break;
                    case ReportParagraphBlock paragraph:
                        WriteParagraph(context, ref row, paragraph.Text);
                        break;
                    case ReportKeyValueBlock keyValue:
                        WriteKeyValue(context, ref row, keyValue);
                        break;
                    case ReportMetricsBlock metrics:
                        WriteMetrics(context, ref row, metrics);
                        break;
                    case ReportTableBlock table:
                        WriteTable(context, ref row, table);
                        break;
                    case ReportImageBlock image:
                        WriteImage(context, ref row, model, image);
                        break;
                    case ReportPageBreakBlock:
                        if (row > 1)
                        {
                            worksheet.PageSetup.AddHorizontalPageBreak(row - 1);
                        }

                        break;
                    case ReportLineageBlock lineage:
                        WriteLineage(context, ref row, lineage);
                        break;
                    case ReportChartBlock chart:
                        ReportRenderSupport.AddChartFallbackWarning(warnings, chart);
                        WriteChart(context, ref row, chart);
                        break;
                    default:
                        throw new ReportingValidationException(
                            $"Unsupported block kind '{section.Kind}'.",
                            ReportCompatibilityValidator.UnsupportedBlockCode);
                }
            }

            using var output = new MemoryStream();
            workbook.SaveAs(output);
            var normalized = ReportPackageNormalizer.Normalize(
                output.ToArray(),
                model.Metadata.AsOf,
                pictureDescriptions);
            return ReportRenderSupport.BuildResult(this, model, normalized, warnings);
        }
        catch (Exception exception) when (exception is not ReportingException
            and not OutOfMemoryException
            and not StackOverflowException)
        {
            throw ReportRenderSupport.WrapFailure(ReportFormats.Xlsx, exception);
        }
    }

    private static void ConfigureWorkbook(XLWorkbook workbook, ReportDocumentMetadata metadata)
    {
        var timestamp = metadata.AsOf.UtcDateTime;
        workbook.Properties.Title = metadata.Title;
        workbook.Properties.Author = "StoryForge";
        workbook.Properties.Company = metadata.OrganizationLabel;
        workbook.Properties.Created = timestamp;
        workbook.Properties.Modified = timestamp;
    }

    private static void ConfigurePage(IXLWorksheet worksheet, ReportTemplate template)
    {
        worksheet.PageSetup.PageOrientation = template.Page.Orientation == ReportOrientations.Landscape
            ? XLPageOrientation.Landscape
            : XLPageOrientation.Portrait;
        worksheet.PageSetup.PaperSize = template.Page.PageSize == ReportPageSizes.Letter
            ? XLPaperSize.LetterPaper
            : XLPaperSize.A4Paper;
        worksheet.PageSetup.Margins.Left = MmToInches(template.Page.MarginLeftMm);
        worksheet.PageSetup.Margins.Right = MmToInches(template.Page.MarginRightMm);
        worksheet.PageSetup.Margins.Top = MmToInches(template.Page.MarginTopMm);
        worksheet.PageSetup.Margins.Bottom = MmToInches(template.Page.MarginBottomMm);
        if (!string.IsNullOrWhiteSpace(template.HeaderText))
        {
            worksheet.PageSetup.Header.Center.AddText(EscapeHeaderFooter(template.HeaderText!));
        }

        if (!string.IsNullOrWhiteSpace(template.FooterText))
        {
            worksheet.PageSetup.Footer.Center.AddText(EscapeHeaderFooter(template.FooterText!));
        }
    }

    private static string EscapeHeaderFooter(string value) =>
        value.Replace("&", "&&", StringComparison.Ordinal);

    private static double MmToInches(decimal millimetres) =>
        (double)(millimetres / 25.4m);

    private static void ConfigureColumns(IXLWorksheet worksheet, ReportDocumentModel model)
    {
        var columns = model.Sections
            .OfType<ReportTableBlock>()
            .Select(table => table.Columns.Count)
            .Append(5)
            .Max();
        worksheet.Column(1).Width = 48;
        for (var index = 2; index <= Math.Min(columns, ReportingLimits.MaxTableColumns); index++)
        {
            worksheet.Column(index).Width = 22;
        }
    }

    private static void WriteDocumentHeader(XlsxContext context, ref int row)
    {
        WriteStyledText(context, ref row, context.Model.Metadata.Title, bold: true, italic: false, context.PrimaryColor, 18);
        if (!string.IsNullOrWhiteSpace(context.Model.Metadata.Subtitle))
        {
            WriteStyledText(context, ref row, context.Model.Metadata.Subtitle!, bold: false, italic: true, MutedColor, 12);
        }

        var labels = string.IsNullOrWhiteSpace(context.Model.Metadata.ProjectLabel)
            ? context.Model.Metadata.OrganizationLabel
            : $"{context.Model.Metadata.OrganizationLabel} / {context.Model.Metadata.ProjectLabel}";
        WriteStyledText(context, ref row, labels, bold: false, italic: false, MutedColor);
        WriteStyledText(
            context,
            ref row,
            $"As of {ReportRenderFormats.FormatTimestamp(context.Model.Metadata.AsOf)} ({context.Model.Metadata.TimeZone})"
            + $" | Generated {ReportRenderFormats.FormatTimestamp(context.Model.Metadata.GeneratedAt)}"
            + $" | {context.Model.Metadata.Sensitivity}",
            bold: false,
            italic: false,
            MutedColor);
        row++;
    }

    private static void WriteHeading(XlsxContext context, ref int row, ReportHeadingBlock heading)
    {
        var size = heading.Level switch
        {
            1 => 16,
            2 => 14,
            3 => 12,
            _ => context.BaseFontSizePt + 1,
        };
        WriteStyledText(context, ref row, heading.Text, bold: true, italic: false, context.PrimaryColor, size);
    }

    private static void WriteParagraph(XlsxContext context, ref int row, string text)
    {
        var cell = context.Worksheet.Cell(row, 1);
        SetText(cell, text);
        StyleCell(context, cell, bold: false, italic: false, color: null, fill: null, wrap: true);
        row += Math.Max(1, text.Split('\n').Length);
        row++;
    }

    private static void WriteKeyValue(XlsxContext context, ref int row, ReportKeyValueBlock keyValue)
    {
        WriteBlockTitle(context, ref row, keyValue.Title);
        foreach (var item in keyValue.Items)
        {
            var label = context.Worksheet.Cell(row, 1);
            SetText(label, item.Label);
            StyleCell(context, label, bold: true, italic: false, color: null, fill: null);
            var value = context.Worksheet.Cell(row, 2);
            SetText(value, item.Value);
            StyleCell(context, value, bold: false, italic: false, color: null, fill: null, wrap: true);
            row++;
        }

        row++;
    }

    private static void WriteMetrics(XlsxContext context, ref int row, ReportMetricsBlock metrics)
    {
        WriteBlockTitle(context, ref row, metrics.Title);
        WriteRowHeader(context, ref row, ["Metric", "Value"]);
        foreach (var metric in metrics.Metrics)
        {
            var label = context.Worksheet.Cell(row, 1);
            SetText(label, metric.Label);
            StyleCell(context, label, bold: false, italic: false, color: null, fill: null);
            var value = context.Worksheet.Cell(row, 2);
            SetText(
                value,
                string.IsNullOrWhiteSpace(metric.Unit)
                    ? metric.Value
                    : $"{metric.Value} {metric.Unit}");
            StyleCell(context, value, bold: false, italic: false, color: null, fill: null);
            row++;
        }

        row++;
    }

    private static void WriteTable(XlsxContext context, ref int row, ReportTableBlock table)
    {
        WriteBlockTitle(context, ref row, table.Title);
        var formats = table.Columns
            .Select((column, index) => ReportRenderFormats.Resolve(
                column.ValueType,
                column.Format,
                $"table column '{column.Name}'"))
            .ToArray();
        var headers = table.Columns.Select(column => column.Label).ToArray();
        WriteRowHeader(context, ref row, headers);
        foreach (var tableRow in table.Rows)
        {
            for (var index = 0; index < table.Columns.Count; index++)
            {
                var column = table.Columns[index];
                var cell = context.Worksheet.Cell(row, index + 1);
                SetTypedValue(cell, tableRow.Cells[index], formats[index]);
                StyleCell(
                    context,
                    cell,
                    bold: false,
                    italic: false,
                    color: null,
                    fill: null,
                    alignment: column.Alignment);
            }

            row++;
        }

        if (table.Truncated)
        {
            ReportRenderSupport.AddTableTruncationWarning(context.Warnings, table);
            var cell = context.Worksheet.Cell(row, 1);
            SetText(cell, $"Showing {table.Rows.Count} of {table.TotalRowCount} rows (truncated).");
            StyleCell(context, cell, bold: false, italic: true, color: MutedColor, fill: null);
            row++;
        }

        row++;
    }

    private static void WriteImage(
        XlsxContext context,
        ref int row,
        ReportDocumentModel model,
        ReportImageBlock image)
    {
        var asset = ReportRenderSupport.RequireAsset(model, image.AssetId, "image block");
        WritePicture(context, ref row, asset, image.AltText, 320, 180);
        var label = string.IsNullOrWhiteSpace(image.Caption)
            ? image.AltText
            : $"{image.AltText}: {image.Caption}";
        WriteStyledText(context, ref row, label, bold: false, italic: true, MutedColor);
        row++;
    }

    private static void WritePicture(
        XlsxContext context,
        ref int row,
        ReportResolvedAsset asset,
        string altText,
        int width,
        int height)
    {
        using var stream = new MemoryStream(asset.Asset.Content, writable: false);
        var format = asset.Kind == ReportImageKind.Png
            ? XLPictureFormat.Png
            : XLPictureFormat.Jpeg;
        var picture = context.Worksheet.AddPicture(stream, format);
        var description = string.IsNullOrWhiteSpace(altText) ? "Image" : altText;
        var name = $"{description} ({context.PictureDescriptions.Count + 1})";
        picture.Name = name.Length > 255 ? name[..255] : name;
        context.PictureDescriptions.Add(description.Length > 1024 ? description[..1024] : description);
        picture.MoveTo(context.Worksheet.Cell(row, 1));
        picture.WithSize(width, height);
        row += Math.Max(12, (height / 20) + 2);
    }

    private static void WriteLineage(XlsxContext context, ref int row, ReportLineageBlock lineage)
    {
        WriteBlockTitle(context, ref row, lineage.Title);
        WriteRowHeader(context, ref row, ["Source type", "Source ID", "Source version", "Label", "Detail"]);
        foreach (var entry in lineage.Entries)
        {
            var values = new[]
            {
                entry.SourceType,
                entry.SourceId,
                entry.SourceVersion ?? string.Empty,
                entry.Label ?? string.Empty,
                entry.Detail ?? string.Empty,
            };
            for (var index = 0; index < values.Length; index++)
            {
                var cell = context.Worksheet.Cell(row, index + 1);
                SetText(cell, values[index]);
                StyleCell(context, cell, bold: false, italic: false, color: null, fill: null, wrap: index == 4);
            }

            row++;
        }

        row++;
    }

    private static void WriteChart(XlsxContext context, ref int row, ReportChartBlock chart)
    {
        WriteBlockTitle(context, ref row, chart.Title);
        WriteRowHeader(context, ref row, ["Series", "Point", "Value"]);
        var valueFormat = ReportRenderFormats.Resolve(ReportValueTypes.Number, null, "chart value");
        foreach (var series in chart.Series)
        {
            foreach (var point in series.Points)
            {
                SetText(context.Worksheet.Cell(row, 1), series.Label);
                SetText(context.Worksheet.Cell(row, 2), point.Label);
                SetTypedValue(
                    context.Worksheet.Cell(row, 3),
                    point.Value is null
                        ? new ReportValue(ReportValueTypes.Null)
                        : new ReportValue(ReportValueTypes.Number, Number: point.Value.Value),
                    valueFormat);
                for (var column = 1; column <= 3; column++)
                {
                    StyleCell(
                        context,
                        context.Worksheet.Cell(row, column),
                        bold: false,
                        italic: false,
                        color: null,
                        fill: null);
                }

                row++;
            }
        }

        row++;
    }

    private static void WriteBlockTitle(XlsxContext context, ref int row, string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        WriteStyledText(context, ref row, title!, bold: true, italic: false, context.PrimaryColor, context.BaseFontSizePt + 1);
    }

    private static void WriteRowHeader(XlsxContext context, ref int row, IReadOnlyList<string> labels)
    {
        for (var index = 0; index < labels.Count; index++)
        {
            var cell = context.Worksheet.Cell(row, index + 1);
            SetText(cell, labels[index]);
            StyleCell(context, cell, bold: true, italic: false, color: null, fill: HeaderFill);
        }

        row++;
    }

    private static void WriteStyledText(
        XlsxContext context,
        ref int row,
        string text,
        bool bold,
        bool italic,
        string? color,
        double? fontSize = null)
    {
        var cell = context.Worksheet.Cell(row, 1);
        SetText(cell, text);
        StyleCell(context, cell, bold, italic, color, null, wrap: true, fontSize: fontSize);
        row++;
    }

    private static void StyleCell(
        XlsxContext context,
        IXLCell cell,
        bool bold,
        bool italic,
        string? color,
        string? fill,
        bool wrap = false,
        double? fontSize = null,
        string alignment = ReportTextAlignments.Left)
    {
        cell.Style.Font.FontName = context.Font;
        cell.Style.Font.FontSize = fontSize ?? context.BaseFontSizePt;
        cell.Style.Font.Bold = bold;
        cell.Style.Font.Italic = italic;
        if (color is not null)
        {
            cell.Style.Font.FontColor = XLColor.FromHtml($"#{color}");
        }

        if (fill is not null)
        {
            cell.Style.Fill.PatternType = XLFillPatternValues.Solid;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml($"#{fill}");
        }

        cell.Style.Alignment.WrapText = wrap;
        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        cell.Style.Alignment.Horizontal = alignment switch
        {
            ReportTextAlignments.Center => XLAlignmentHorizontalValues.Center,
            ReportTextAlignments.Right => XLAlignmentHorizontalValues.Right,
            _ => XLAlignmentHorizontalValues.Left,
        };
    }

    /// <summary>Writes literal text; user data is never stored as a formula.</summary>
    private static void SetText(IXLCell cell, string text)
    {
        cell.SetValue((XLCellValue)text);
        cell.Style.NumberFormat.Format = "@";
    }

    private static void SetTypedValue(IXLCell cell, ReportValue value, ReportColumnFormat format)
    {
        switch (value.Type)
        {
            case ReportValueTypes.Null:
                SetText(cell, ReportRenderFormats.MissingMarker);
                break;
            case ReportValueTypes.Text:
                SetText(cell, value.Text ?? string.Empty);
                break;
            case ReportValueTypes.Integer:
            case ReportValueTypes.Number:
                if (value.Number is null)
                {
                    SetText(cell, ReportRenderFormats.MissingMarker);
                    break;
                }

                cell.SetValue((XLCellValue)(double)value.Number.Value);
                if (format.ExcelPattern is not null)
                {
                    cell.Style.NumberFormat.Format = format.ExcelPattern;
                }

                break;
            case ReportValueTypes.Boolean:
                if (value.Boolean is null)
                {
                    SetText(cell, ReportRenderFormats.MissingMarker);
                    break;
                }

                cell.SetValue((XLCellValue)value.Boolean.Value);
                break;
            case ReportValueTypes.Date:
            case ReportValueTypes.DateTime:
                if (value.Timestamp is null)
                {
                    SetText(cell, ReportRenderFormats.MissingMarker);
                    break;
                }

                var timestamp = DateTime.SpecifyKind(
                    value.Timestamp.Value.UtcDateTime,
                    DateTimeKind.Unspecified);
                cell.SetValue((XLCellValue)timestamp);
                cell.Style.NumberFormat.Format = format.ExcelPattern ?? "yyyy-mm-dd";
                break;
            default:
                SetText(cell, ReportRenderFormats.MissingMarker);
                break;
        }
    }

    private sealed record XlsxContext(
        IXLWorksheet Worksheet,
        ReportTemplate Template,
        ReportDocumentModel Model,
        string Font,
        double BaseFontSizePt,
        string PrimaryColor,
        List<string> Warnings,
        List<string> PictureDescriptions);
}
