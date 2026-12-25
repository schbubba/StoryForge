using System.Globalization;
using System.Text;

namespace StoryForge.Reporting.Renderers;

internal sealed record PdfDocumentHtml(
    string Html,
    string HeaderTemplate,
    string FooterTemplate,
    string PageSize,
    string Orientation,
    decimal MarginTopMm,
    decimal MarginRightMm,
    decimal MarginBottomMm,
    decimal MarginLeftMm,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Builds escaped, self-contained HTML for the isolated Chromium worker.
/// All report data is HTML-escaped; images are embedded as validated data
/// URLs; no script, link, remote URL or stylesheet is emitted.
/// </summary>
internal sealed class PdfReportHtmlBuilder
{
    private const string EmptyCellMarker = ReportRenderFormats.MissingMarker;
    private const string MutedColor = "6B7280";
    private const string BorderColor = "BFBFBF";
    private const string HeaderFill = "E5E7EB";
    private const string ShadeFill = "F3F4F6";

    private readonly ReportDocumentModel _model;
    private readonly ReportTemplate _template;
    private readonly ICollection<string> _warnings;
    private readonly string _primaryColor;
    private readonly string _fontCss;
    private readonly string _baseFontCss;
    private readonly string _cssLength;

    public PdfReportHtmlBuilder(
        ReportDocumentModel model,
        ReportTemplate template,
        ICollection<string> warnings)
    {
        _model = model;
        _template = template;
        _warnings = warnings;
        _primaryColor = ReportRenderSupport.Color(template, "primary", "1F2937");
        _fontCss = $"'{CssFontName(ReportRenderSupport.PrimaryFont(template))}', Arial, sans-serif";
        _baseFontCss = template.Typography.BaseFontSizePt.ToString("0.##", CultureInfo.InvariantCulture);
        _cssLength = $"{_baseFontCss}pt";
    }

    public PdfDocumentHtml Build()
    {
        var body = new StringBuilder();
        WriteDocumentHeader(body);
        foreach (var section in _model.Sections)
        {
            switch (section)
            {
                case ReportHeadingBlock heading:
                    body.Append($"<h{heading.Level + 1}>")
                        .Append(EscapeWithLineBreaks(heading.Text))
                        .Append($"</h{heading.Level + 1}>");
                    break;
                case ReportParagraphBlock paragraph:
                    body.Append("<p>")
                        .Append(EscapeWithLineBreaks(paragraph.Text))
                        .Append("</p>");
                    break;
                case ReportKeyValueBlock keyValue:
                    AppendBlockTitle(body, keyValue.Title);
                    body.Append("<table class=\"kv\"><tbody>");
                    foreach (var item in keyValue.Items)
                    {
                        body.Append("<tr><th scope=\"row\">")
                            .Append(EscapeWithLineBreaks(item.Label))
                            .Append("</th><td>")
                            .Append(EscapeWithLineBreaks(item.Value))
                            .Append("</td></tr>");
                    }

                    body.Append("</tbody></table>");
                    break;
                case ReportMetricsBlock metrics:
                    AppendBlockTitle(body, metrics.Title);
                    body.Append("<div class=\"metrics\">");
                    foreach (var metric in metrics.Metrics)
                    {
                        var value = string.IsNullOrWhiteSpace(metric.Unit)
                            ? metric.Value
                            : $"{metric.Value} {metric.Unit}";
                        body.Append("<div class=\"metric\"><div class=\"metric-label\">")
                            .Append(EscapeWithLineBreaks(metric.Label))
                            .Append("</div><div class=\"metric-value\">")
                            .Append(EscapeWithLineBreaks(value))
                            .Append("</div></div>");
                    }

                    body.Append("</div>");
                    break;
                case ReportTableBlock table:
                    AppendDataTable(body, table);
                    break;
                case ReportImageBlock image:
                    AppendImage(body, image);
                    break;
                case ReportPageBreakBlock:
                    body.Append("<div class=\"page-break\"></div>");
                    break;
                case ReportLineageBlock lineage:
                    AppendBlockTitle(body, lineage.Title);
                    AppendTextTable(
                        body,
                        ["Source type", "Source ID", "Source version", "Label", "Detail"],
                        lineage.Entries
                            .Select(entry => new[]
                            {
                                entry.SourceType,
                                entry.SourceId,
                                entry.SourceVersion ?? EmptyCellMarker,
                                entry.Label ?? EmptyCellMarker,
                                entry.Detail ?? EmptyCellMarker,
                            })
                            .ToArray());
                    break;
                case ReportChartBlock chart:
                    ReportRenderSupport.AddChartFallbackWarning(_warnings, chart);
                    AppendBlockTitle(body, chart.Title);
                    AppendTextTable(
                        body,
                        ["Series", "Point", "Value"],
                        chart.Series
                            .SelectMany(series => series.Points.Select(point => new[]
                            {
                                series.Label,
                                point.Label,
                                point.Value is null
                                    ? EmptyCellMarker
                                    : FormatNumber(point.Value.Value),
                            }))
                            .ToArray());
                    break;
                default:
                    throw new ReportingValidationException(
                        $"Unsupported block kind '{section.Kind}'.",
                        ReportCompatibilityValidator.UnsupportedBlockCode);
            }
        }

        var page = _template.Page;
        var pageSize = page.PageSize == ReportPageSizes.Letter ? "Letter" : "A4";
        var orientation = page.Orientation == ReportOrientations.Landscape
            ? "landscape"
            : "portrait";
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>")
            .Append(Escape(_model.Metadata.Title))
            .Append("</title><style>")
            .Append(BuildStyles(pageSize, orientation))
            .Append("</style></head><body>")
            .Append(body)
            .Append("</body></html>");
        return new PdfDocumentHtml(
            html.ToString(),
            BuildHeaderTemplate(),
            BuildFooterTemplate(),
            pageSize,
            orientation,
            page.MarginTopMm,
            page.MarginRightMm,
            page.MarginBottomMm,
            page.MarginLeftMm,
            _warnings.ToArray());
    }

    private string BuildStyles(string pageSize, string orientation)
    {
        var headingScale = 1.25m;
        var h2 = (_template.Typography.BaseFontSizePt * headingScale)
            .ToString("0.##", CultureInfo.InvariantCulture);
        var h3 = (_template.Typography.BaseFontSizePt * 1.1m)
            .ToString("0.##", CultureInfo.InvariantCulture);
        return $$"""
            @page { size: {{pageSize}} {{orientation}}; }
            html, body { margin: 0; padding: 0; }
            body { font-family: {{_fontCss}}; font-size: {{_cssLength}}; color: #1F2937; line-height: 1.35; }
            h1 { margin: 0 0 4pt; font-size: 20pt; color: #{{_primaryColor}}; }
            h2, h3, h4, h5 { margin: 10pt 0 4pt; color: #{{_primaryColor}}; break-after: avoid; }
            h2 { font-size: 19pt; }
            h3 { font-size: {{h2}}pt; }
            h4, h5 { font-size: {{h3}}pt; }
            p { margin: 0 0 6pt; }
            .doc-header { border-bottom: 1pt solid #{{BorderColor}}; margin-bottom: 10pt; padding-bottom: 6pt; }
            .doc-header .subtitle { margin: 0 0 4pt; font-style: italic; font-size: 12pt; color: #{{MutedColor}}; }
            .doc-header .meta { margin: 0; color: #{{MutedColor}}; }
            .block-title { margin: 10pt 0 4pt; font-weight: bold; color: #{{_primaryColor}}; break-after: avoid; }
            .note { margin: 3pt 0 8pt; font-style: italic; color: #{{MutedColor}}; }
            table { width: 100%; border-collapse: collapse; margin: 3pt 0 8pt; }
            th, td { border: 0.5pt solid #{{BorderColor}}; padding: 3pt 5pt; vertical-align: top; text-align: left; overflow-wrap: anywhere; word-wrap: break-word; }
            thead th { background: #{{HeaderFill}}; font-weight: bold; }
            thead { display: table-header-group; }
            tr { break-inside: avoid; }
            table.kv th { width: 32%; background: #{{ShadeFill}}; }
            .align-center { text-align: center; }
            .align-right { text-align: right; }
            .metrics { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 5pt; margin: 3pt 0 8pt; }
            .metric { border: 0.5pt solid #{{BorderColor}}; border-radius: 2pt; padding: 5pt 7pt; break-inside: avoid; }
            .metric-label { color: #{{MutedColor}}; font-size: 8.5pt; }
            .metric-value { font-size: 13pt; font-weight: bold; color: #{{_primaryColor}}; }
            .report-image { margin: 6pt 0 10pt; break-inside: avoid; }
            .report-image img { max-width: 100%; max-height: 190mm; height: auto; }
            .report-image figcaption { margin-top: 2pt; font-style: italic; color: #{{MutedColor}}; }
            .page-break { break-before: page; page-break-before: always; height: 0; }
            """;
    }

    private void WriteDocumentHeader(StringBuilder body)
    {
        var metadata = _model.Metadata;
        var labels = string.IsNullOrWhiteSpace(metadata.ProjectLabel)
            ? metadata.OrganizationLabel
            : $"{metadata.OrganizationLabel} / {metadata.ProjectLabel}";
        body.Append("<header class=\"doc-header\"><h1>")
            .Append(Escape(metadata.Title))
            .Append("</h1>");
        if (!string.IsNullOrWhiteSpace(metadata.Subtitle))
        {
            body.Append("<p class=\"subtitle\">")
                .Append(Escape(metadata.Subtitle!))
                .Append("</p>");
        }

        body.Append("<p class=\"meta\">")
            .Append(Escape(labels))
            .Append("</p><p class=\"meta\">As of ")
            .Append(Escape(ReportRenderFormats.FormatTimestamp(metadata.AsOf)))
            .Append(" (")
            .Append(Escape(metadata.TimeZone))
            .Append(") | Generated ")
            .Append(Escape(ReportRenderFormats.FormatTimestamp(metadata.GeneratedAt)))
            .Append(" | ")
            .Append(Escape(metadata.Sensitivity))
            .Append("</p></header>");
    }

    private void AppendBlockTitle(StringBuilder body, string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        body.Append("<div class=\"block-title\">")
            .Append(Escape(title!))
            .Append("</div>");
    }

    private void AppendDataTable(StringBuilder body, ReportTableBlock table)
    {
        AppendBlockTitle(body, table.Title);
        var formats = table.Columns
            .Select(column => ReportRenderFormats.Resolve(
                column.ValueType,
                column.Format,
                $"table column '{column.Name}'"))
            .ToArray();
        body.Append("<table class=\"data\"><thead><tr>");
        foreach (var column in table.Columns)
        {
            body.Append("<th scope=\"col\" class=\"")
                .Append(AlignmentClass(column.Alignment))
                .Append("\">")
                .Append(Escape(column.Label))
                .Append("</th>");
        }

        body.Append("</tr></thead><tbody>");
        foreach (var row in table.Rows)
        {
            body.Append("<tr>");
            for (var index = 0; index < table.Columns.Count; index++)
            {
                var text = ReportRenderFormats.FormatValue(row.Cells[index], formats[index]);
                body.Append("<td class=\"")
                    .Append(AlignmentClass(table.Columns[index].Alignment))
                    .Append("\">")
                    .Append(EscapeWithLineBreaks(text))
                    .Append("</td>");
            }

            body.Append("</tr>");
        }

        body.Append("</tbody></table>");
        if (table.Truncated)
        {
            ReportRenderSupport.AddTableTruncationWarning(_warnings, table);
            body.Append("<p class=\"note\">Showing ")
                .Append(table.Rows.Count.ToString(CultureInfo.InvariantCulture))
                .Append(" of ")
                .Append(table.TotalRowCount.ToString(CultureInfo.InvariantCulture))
                .Append(" rows (truncated).</p>");
        }
    }

    private void AppendTextTable(
        StringBuilder body,
        IReadOnlyList<string> headers,
        IReadOnlyList<string[]> rows)
    {
        body.Append("<table><thead><tr>");
        foreach (var header in headers)
        {
            body.Append("<th scope=\"col\">").Append(Escape(header)).Append("</th>");
        }

        body.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            body.Append("<tr>");
            for (var index = 0; index < headers.Count; index++)
            {
                var value = index < row.Length ? row[index] : string.Empty;
                body.Append("<td>").Append(EscapeWithLineBreaks(value)).Append("</td>");
            }

            body.Append("</tr>");
        }

        body.Append("</tbody></table>");
    }

    private void AppendImage(StringBuilder body, ReportImageBlock image)
    {
        var asset = ReportRenderSupport.RequireAsset(_model, image.AssetId, "image block");
        var payload = Convert.ToBase64String(asset.Asset.Content);
        body.Append("<figure class=\"report-image\"><img src=\"data:")
            .Append(asset.Asset.MediaType)
            .Append(";base64,")
            .Append(payload)
            .Append("\" alt=\"")
            .Append(Escape(image.AltText))
            .Append("\">");
        if (!string.IsNullOrWhiteSpace(image.Caption))
        {
            body.Append("<figcaption>")
                .Append(EscapeWithLineBreaks(image.Caption!))
                .Append("</figcaption>");
        }

        body.Append("</figure>");
    }

    private string BuildHeaderTemplate()
    {
        var content = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_template.LogoAssetId))
        {
            var logo = ReportRenderSupport.RequireAsset(
                _model,
                _template.LogoAssetId!,
                "template logoAssetId");
            content.Append("<img src=\"data:")
                .Append(logo.Asset.MediaType)
                .Append(";base64,")
                .Append(Convert.ToBase64String(logo.Asset.Content))
                .Append("\" alt=\"")
                .Append(Escape(logo.Asset.AltText))
                .Append("\" style=\"height:20px; max-width:110px; vertical-align:middle; margin-right:8px;\">");
        }

        if (!string.IsNullOrWhiteSpace(_template.HeaderText))
        {
            content.Append("<span style=\"vertical-align:middle;\">")
                .Append(Escape(_template.HeaderText!))
                .Append("</span>");
        }

        var left = content.Length == 0 ? "&nbsp;" : content.ToString();
        return $"<div style=\"width:100%; font-family: {_fontCss}; font-size: 8pt; color: #{MutedColor};\">"
            + $"<table style=\"width:100%; border-collapse: collapse; border: 0;\"><tr>"
            + $"<td style=\"border:0; padding:0; text-align:left; vertical-align:middle;\">{left}</td>"
            + $"<td style=\"border:0; padding:0; text-align:right; vertical-align:middle;\">StoryForge</td>"
            + "</tr></table></div>";
    }

    private string BuildFooterTemplate()
    {
        var footerText = string.IsNullOrWhiteSpace(_template.FooterText)
            ? string.Empty
            : Escape(_template.FooterText!);
        return $"<div style=\"width:100%; font-family: {_fontCss}; font-size: 8pt; color: #{MutedColor};\">"
            + "<table style=\"width:100%; border-collapse: collapse; border: 0;\"><tr>"
            + $"<td style=\"border:0; padding:0; text-align:left;\">{footerText}</td>"
            + "<td style=\"border:0; padding:0; text-align:right;\">Page <span class=\"pageNumber\"></span> of <span class=\"totalPages\"></span></td>"
            + "</tr></table></div>";
    }

    private static string AlignmentClass(string alignment) =>
        alignment switch
        {
            ReportTextAlignments.Center => "align-center",
            ReportTextAlignments.Right => "align-right",
            _ => "align-left",
        };

    private static string CssFontName(string family)
    {
        var builder = new StringBuilder(family.Length);
        foreach (var character in family)
        {
            if (char.IsLetterOrDigit(character) || character is ' ' or '-')
            {
                builder.Append(character);
            }
        }

        var value = builder.ToString().Trim();
        return value.Length == 0 ? "Arial" : value;
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length + 16);
        foreach (var character in value)
        {
            switch (character)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                case '\'':
                    builder.Append("&#39;");
                    break;
                default:
                    if (character < 0x20 && character is not '\n' and not '\r' and not '\t')
                    {
                        builder.Append(' ');
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static string EscapeWithLineBreaks(string? value) =>
        Escape(value)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal);

    private static string FormatNumber(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);
}
