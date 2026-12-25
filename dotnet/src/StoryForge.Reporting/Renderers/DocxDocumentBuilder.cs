using System.Globalization;
using System.Text;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace StoryForge.Reporting.Renderers;

internal sealed class DocxDocumentBuilder
{
    private const string HeaderFill = "E5E7EB";
    private const string BorderColor = "BFBFBF";
    private const string MutedColor = "6B7280";
    private const string EmptyCellMarker = ReportRenderFormats.MissingMarker;

    private readonly WordprocessingDocument _document;
    private readonly MainDocumentPart _mainPart;
    private readonly W.Body _body;
    private readonly ReportDocumentModel _model;
    private readonly ReportTemplate _template;
    private readonly ICollection<string> _warnings;
    private readonly string _primaryColor;
    private readonly int _baseHalfPoints;
    private readonly int _contentWidthTwips;
    private uint _nextDrawingId = 1;

    public DocxDocumentBuilder(
        WordprocessingDocument document,
        ReportDocumentModel model,
        ReportTemplate template,
        ICollection<string> warnings)
    {
        _document = document;
        _model = model;
        _template = template;
        _warnings = warnings;
        _primaryColor = ReportRenderSupport.Color(template, "primary", "1F2937");
        _baseHalfPoints = (int)Math.Round(template.Typography.BaseFontSizePt * 2m);
        _mainPart = _document.AddMainDocumentPart();
        _mainPart.Document = new W.Document();
        _body = new W.Body();
        _mainPart.Document.Append(_body);
        DocxPackageSupport.AddStyles(
            _mainPart,
            ReportRenderSupport.PrimaryFont(template),
            _primaryColor,
            _baseHalfPoints);
        _contentWidthTwips = ContentWidthTwips();
    }

    public void Build()
    {
        WriteDocumentHeader();
        foreach (var section in _model.Sections)
        {
            switch (section)
            {
                case ReportHeadingBlock heading:
                    _body.Append(TextParagraph(
                        heading.Text,
                        styleId: $"Heading{heading.Level}"));
                    break;
                case ReportParagraphBlock paragraph:
                    _body.Append(TextParagraph(paragraph.Text));
                    break;
                case ReportKeyValueBlock keyValue:
                    AppendBlockTitle(keyValue.Title);
                    AppendTextTable(
                        headers: null,
                        keyValue.Items
                            .Select(item => new[] { item.Label, item.Value })
                            .ToArray(),
                        boldFirstColumn: true);
                    break;
                case ReportMetricsBlock metrics:
                    AppendBlockTitle(metrics.Title);
                    AppendTextTable(
                        headers: ["Metric", "Value"],
                        metrics.Metrics
                            .Select(metric => new[]
                            {
                                metric.Label,
                                string.IsNullOrWhiteSpace(metric.Unit)
                                    ? metric.Value
                                    : $"{metric.Value} {metric.Unit}",
                            })
                            .ToArray(),
                        boldFirstColumn: false);
                    break;
                case ReportTableBlock table:
                    AppendDataTable(table);
                    break;
                case ReportImageBlock image:
                    AppendImage(image);
                    break;
                case ReportPageBreakBlock:
                    _body.Append(new W.Paragraph(
                        new W.Run(new W.Break { Type = W.BreakValues.Page })));
                    break;
                case ReportLineageBlock lineage:
                    AppendBlockTitle(lineage.Title);
                    AppendTextTable(
                        headers: ["Source type", "Source ID", "Source version", "Label", "Detail"],
                        lineage.Entries
                            .Select(entry => new[]
                            {
                                entry.SourceType,
                                entry.SourceId,
                                entry.SourceVersion ?? EmptyCellMarker,
                                entry.Label ?? EmptyCellMarker,
                                entry.Detail ?? EmptyCellMarker,
                            })
                            .ToArray(),
                        boldFirstColumn: false);
                    break;
                case ReportChartBlock chart:
                    ReportRenderSupport.AddChartFallbackWarning(_warnings, chart);
                    AppendBlockTitle(chart.Title);
                    AppendTextTable(
                        headers: ["Series", "Point", "Value"],
                        chart.Series
                            .SelectMany(series => series.Points.Select(point => new[]
                            {
                                series.Label,
                                point.Label,
                                point.Value is null
                                    ? EmptyCellMarker
                                    : FormatNumber(point.Value.Value),
                            }))
                            .ToArray(),
                        boldFirstColumn: false);
                    break;
                default:
                    throw new ReportingValidationException(
                        $"Unsupported block kind '{section.Kind}'.",
                        ReportCompatibilityValidator.UnsupportedBlockCode);
            }
        }

        AppendTemplateFooterAndSection();
    }

    public void WritePackageProperties(ReportDocumentMetadata metadata) =>
        DocxPackageSupport.WritePackageProperties(_document, metadata);

    private static W.FontSize HalfPointSize(int halfPoints) =>
        DocxPackageSupport.HalfPointSize(halfPoints);

    private void WriteDocumentHeader()
    {
        var metadata = _model.Metadata;
        var title = NewParagraph();
        title.Append(CreateRun(metadata.Title, bold: true, sizeHalf: 40, color: _primaryColor));
        _body.Append(title);

        if (!string.IsNullOrWhiteSpace(metadata.Subtitle))
        {
            var subtitle = NewParagraph();
            subtitle.Append(CreateRun(metadata.Subtitle!, italic: true, sizeHalf: 24, color: MutedColor));
            _body.Append(subtitle);
        }

        var labels = string.IsNullOrWhiteSpace(metadata.ProjectLabel)
            ? metadata.OrganizationLabel
            : $"{metadata.OrganizationLabel} / {metadata.ProjectLabel}";
        _body.Append(TextParagraph(labels, color: MutedColor));
        _body.Append(TextParagraph(
            $"As of {ReportRenderFormats.FormatTimestamp(metadata.AsOf)} ({metadata.TimeZone})"
            + $" | Generated {ReportRenderFormats.FormatTimestamp(metadata.GeneratedAt)}"
            + $" | {metadata.Sensitivity}",
            color: MutedColor));
    }

    private void AppendBlockTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var paragraph = NewParagraph();
        paragraph.Append(CreateRun(
            title!,
            bold: true,
            sizeHalf: _baseHalfPoints + 2,
            color: _primaryColor));
        _body.Append(paragraph);
    }

    private void AppendTextTable(
        IReadOnlyList<string>? headers,
        IReadOnlyList<string[]> rows,
        bool boldFirstColumn)
    {
        var columnCount = headers?.Count ?? (rows.Count > 0 ? rows[0].Length : 1);
        if (rows.Count == 0 && headers is null)
        {
            return;
        }

        var table = CreateTable(columnCount);
        if (headers is not null)
        {
            var headerRow = new W.TableRow();
            foreach (var header in headers)
            {
                headerRow.Append(CreateCell(
                    header,
                    bold: true,
                    header: true,
                    alignment: ReportTextAlignments.Left));
            }

            table.Append(headerRow);
        }

        foreach (var row in rows)
        {
            var tableRow = new W.TableRow();
            for (var index = 0; index < columnCount; index++)
            {
                var value = index < row.Length ? row[index] : string.Empty;
                tableRow.Append(CreateCell(
                    value,
                    bold: boldFirstColumn && index == 0,
                    header: false,
                    alignment: ReportTextAlignments.Left));
            }

            table.Append(tableRow);
        }

        _body.Append(table);
        _body.Append(new W.Paragraph());
    }

    private void AppendDataTable(ReportTableBlock table)
    {
        AppendBlockTitle(table.Title);
        var formats = table.Columns
            .Select(column => ReportRenderFormats.Resolve(
                column.ValueType,
                column.Format,
                $"table column '{column.Name}'"))
            .ToArray();
        var element = CreateTable(table.Columns.Count);
        var headerRow = new W.TableRow();
        foreach (var column in table.Columns)
        {
            headerRow.Append(CreateCell(
                column.Label,
                bold: true,
                header: true,
                alignment: column.Alignment));
        }

        element.Append(headerRow);
        foreach (var row in table.Rows)
        {
            var tableRow = new W.TableRow();
            for (var index = 0; index < table.Columns.Count; index++)
            {
                var text = ReportRenderFormats.FormatValue(row.Cells[index], formats[index]);
                tableRow.Append(CreateCell(
                    text,
                    bold: false,
                    header: false,
                    alignment: table.Columns[index].Alignment));
            }

            element.Append(tableRow);
        }

        _body.Append(element);
        if (table.Truncated)
        {
            ReportRenderSupport.AddTableTruncationWarning(_warnings, table);
            _body.Append(TextParagraph(
                $"Showing {table.Rows.Count} of {table.TotalRowCount} rows (truncated).",
                italic: true,
                color: MutedColor));
        }
        else
        {
            _body.Append(new W.Paragraph());
        }
    }

    private void AppendImage(ReportImageBlock image)
    {
        var asset = ReportRenderSupport.RequireAsset(_model, image.AssetId, "image block");
        var imagePart = _mainPart.AddImagePart(ImagePartTypeFor(asset));
        using (var stream = new MemoryStream(asset.Asset.Content, writable: false))
        {
            imagePart.FeedData(stream);
        }

        var relationshipId = _mainPart.GetIdOfPart(imagePart);
        var paragraph = NewParagraph();
        paragraph.Append(new W.Run(InlineDrawing(
            _nextDrawingId++,
            relationshipId,
            image.AltText,
            cx: 3657600,
            cy: 2057400)));
        _body.Append(paragraph);
        if (!string.IsNullOrWhiteSpace(image.Caption))
        {
            _body.Append(TextParagraph(image.Caption!, italic: true, color: MutedColor));
        }
    }

    private W.Table CreateTable(int columnCount)
    {
        var width = Math.Max(600, _contentWidthTwips / Math.Max(1, columnCount));
        var widthText = width.ToString(CultureInfo.InvariantCulture);
        var grid = new W.TableGrid();
        for (var index = 0; index < columnCount; index++)
        {
            grid.Append(new W.GridColumn { Width = widthText });
        }

        var table = new W.Table(
            new W.TableProperties(
                new W.TableWidth
                {
                    Width = "5000",
                    Type = W.TableWidthUnitValues.Pct,
                },
                new W.TableBorders(
                    Border<W.TopBorder>(),
                    Border<W.LeftBorder>(),
                    Border<W.BottomBorder>(),
                    Border<W.RightBorder>(),
                    Border<W.InsideHorizontalBorder>(),
                    Border<W.InsideVerticalBorder>())),
            grid);
        return table;
    }

    private static T Border<T>()
        where T : W.BorderType, new() =>
        new()
        {
            Val = W.BorderValues.Single,
            Size = 4U,
            Color = BorderColor,
        };

    private W.TableCell CreateCell(
        string text,
        bool bold,
        bool header,
        string alignment)
    {
        var properties = new W.TableCellProperties(
            new W.TableCellWidth
            {
                Width = "1000",
                Type = W.TableWidthUnitValues.Auto,
            });
        if (header)
        {
            properties.Append(new W.Shading
            {
                Val = W.ShadingPatternValues.Clear,
                Fill = HeaderFill,
            });
        }

        var paragraph = NewParagraph(alignment);
        AppendTextRuns(paragraph, text, bold: bold, italic: false, color: null, sizeHalf: null);
        return new W.TableCell(properties, paragraph);
    }

    private W.Paragraph TextParagraph(
        string text,
        string? styleId = null,
        bool bold = false,
        bool italic = false,
        string? color = null)
    {
        var paragraph = NewParagraph();
        if (styleId is not null)
        {
            paragraph.ParagraphProperties = new W.ParagraphProperties(
                new W.ParagraphStyleId { Val = styleId });
        }

        AppendTextRuns(paragraph, text, bold, italic, color, null);
        return paragraph;
    }

    private static W.Paragraph NewParagraph(string alignment = ReportTextAlignments.Left)
    {
        var paragraph = new W.Paragraph();
        if (alignment != ReportTextAlignments.Left)
        {
            paragraph.ParagraphProperties = new W.ParagraphProperties(
                new W.Justification { Val = Justification(alignment) });
        }

        return paragraph;
    }

    private static W.JustificationValues Justification(string alignment) =>
        alignment switch
        {
            ReportTextAlignments.Center => W.JustificationValues.Center,
            ReportTextAlignments.Right => W.JustificationValues.Right,
            _ => W.JustificationValues.Left,
        };

    private static W.Run CreateRun(
        string text,
        bool bold = false,
        bool italic = false,
        string? color = null,
        int? sizeHalf = null)
    {
        var run = new W.Run();
        if (bold || italic || color is not null || sizeHalf is not null)
        {
            var properties = new W.RunProperties();
            if (bold)
            {
                properties.Append(new W.Bold());
            }

            if (italic)
            {
                properties.Append(new W.Italic());
            }

            if (color is not null)
            {
                properties.Append(new W.Color { Val = color });
            }

            if (sizeHalf is not null)
            {
                properties.Append(HalfPointSize(sizeHalf.Value));
            }

            run.Append(properties);
        }

        run.Append(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static void AppendTextRuns(
        W.Paragraph paragraph,
        string text,
        bool bold,
        bool italic,
        string? color,
        int? sizeHalf)
    {
        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            if (lineIndex > 0)
            {
                paragraph.Append(new W.Run(new W.Break { Type = W.BreakValues.TextWrapping }));
            }

            var segments = lines[lineIndex].Split('\t');
            for (var segmentIndex = 0; segmentIndex < segments.Length; segmentIndex++)
            {
                if (segmentIndex > 0)
                {
                    paragraph.Append(new W.Run(new W.TabChar()));
                }

                if (segments[segmentIndex].Length == 0)
                {
                    continue;
                }

                paragraph.Append(CreateRun(
                    segments[segmentIndex],
                    bold,
                    italic,
                    color,
                    sizeHalf));
            }
        }
    }

    private void AppendTemplateFooterAndSection()
    {
        var section = new W.SectionProperties();
        var headerText = _template.HeaderText;
        var logoId = _template.LogoAssetId;
        if (!string.IsNullOrWhiteSpace(headerText) || !string.IsNullOrWhiteSpace(logoId))
        {
            var headerPart = _mainPart.AddNewPart<HeaderPart>();
            var paragraph = NewParagraph(ReportTextAlignments.Left);
            if (!string.IsNullOrWhiteSpace(headerText))
            {
                AppendTextRuns(
                    paragraph,
                    headerText!,
                    bold: false,
                    italic: true,
                    color: MutedColor,
                    sizeHalf: Math.Max(12, _baseHalfPoints - 2));
            }

            if (!string.IsNullOrWhiteSpace(logoId))
            {
                var logo = ReportRenderSupport.RequireAsset(
                    _model,
                    logoId!,
                    "template logoAssetId");
                var imagePart = headerPart.AddImagePart(ImagePartTypeFor(logo));
                using (var stream = new MemoryStream(logo.Asset.Content, writable: false))
                {
                    imagePart.FeedData(stream);
                }

                paragraph.Append(new W.Run(InlineDrawing(
                    _nextDrawingId++,
                    headerPart.GetIdOfPart(imagePart),
                    logo.Asset.AltText,
                    cx: 731520,
                    cy: 365760)));
            }

            headerPart.Header = new W.Header(paragraph);
            section.Append(new W.HeaderReference
            {
                Type = W.HeaderFooterValues.Default,
                Id = _mainPart.GetIdOfPart(headerPart),
            });
        }

        if (!string.IsNullOrWhiteSpace(_template.FooterText))
        {
            var footerPart = _mainPart.AddNewPart<FooterPart>();
            var paragraph = NewParagraph(ReportTextAlignments.Right);
            AppendTextRuns(
                paragraph,
                _template.FooterText!,
                bold: false,
                italic: true,
                color: MutedColor,
                sizeHalf: Math.Max(12, _baseHalfPoints - 2));
            footerPart.Footer = new W.Footer(paragraph);
            section.Append(new W.FooterReference
            {
                Type = W.HeaderFooterValues.Default,
                Id = _mainPart.GetIdOfPart(footerPart),
            });
        }

        var page = _template.Page;
        var a4 = page.PageSize != ReportPageSizes.Letter;
        var width = a4 ? 11906U : 12240U;
        var height = a4 ? 16838U : 15840U;
        if (page.Orientation == ReportOrientations.Landscape)
        {
            (width, height) = (height, width);
        }

        section.Append(new W.PageSize
        {
            Width = width,
            Height = height,
            Orient = page.Orientation == ReportOrientations.Landscape
                ? W.PageOrientationValues.Landscape
                : W.PageOrientationValues.Portrait,
        });
        section.Append(new W.PageMargin
        {
            Top = MmToTwips(page.MarginTopMm),
            Right = (uint)MmToTwips(page.MarginRightMm),
            Bottom = MmToTwips(page.MarginBottomMm),
            Left = (uint)MmToTwips(page.MarginLeftMm),
            Header = 708,
            Footer = 708,
            Gutter = 0,
        });
        _body.Append(section);
    }

    private int ContentWidthTwips()
    {
        var page = _template.Page;
        var a4 = page.PageSize != ReportPageSizes.Letter;
        var width = a4 ? 11906 : 12240;
        if (page.Orientation == ReportOrientations.Landscape)
        {
            width = a4 ? 16838 : 15840;
        }

        var horizontal = MmToTwips(page.MarginLeftMm) + MmToTwips(page.MarginRightMm);
        return Math.Max(2000, width - horizontal);
    }

    private static int MmToTwips(decimal millimetres) =>
        (int)Math.Round(millimetres * 56.692913m, MidpointRounding.AwayFromZero);

    private static PartTypeInfo ImagePartTypeFor(ReportResolvedAsset asset) =>
        asset.Kind == ReportImageKind.Png ? ImagePartType.Png : ImagePartType.Jpeg;

    private static W.Drawing InlineDrawing(
        uint id,
        string relationshipId,
        string altText,
        long cx,
        long cy)
    {
        var name = string.IsNullOrWhiteSpace(altText) ? "Image" : altText;
        return new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent
                {
                    LeftEdge = 0L,
                    TopEdge = 0L,
                    RightEdge = 0L,
                    BottomEdge = 0L,
                },
                new DW.DocProperties
                {
                    Id = id,
                    Name = name,
                    Description = altText,
                },
                new DW.NonVisualGraphicFrameDrawingProperties(
                    new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties
                                {
                                    Id = 0U,
                                    Name = name,
                                },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList())
                                {
                                    Preset = A.ShapeTypeValues.Rectangle,
                                })))
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture",
                    }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U,
            });
    }

    private static string FormatNumber(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);
}
