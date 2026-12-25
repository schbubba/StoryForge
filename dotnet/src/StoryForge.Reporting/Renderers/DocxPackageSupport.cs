using System.Globalization;
using System.Text;
using System.Xml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace StoryForge.Reporting.Renderers;

internal static class DocxPackageSupport
{
    private const string BaseColor = "1F2937";

    public static void WritePackageProperties(
        WordprocessingDocument document,
        ReportDocumentMetadata metadata)
    {
        var timestamp = ReportRenderFormats.FormatTimestamp(metadata.AsOf);
        var core = document.AddCoreFilePropertiesPart();
        using (var stream = core.GetStream(FileMode.Create, FileAccess.Write))
        using (var writer = XmlWriter.Create(stream, XmlSettings()))
        {
            const string cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
            const string dc = "http://purl.org/dc/elements/1.1/";
            const string dcterms = "http://purl.org/dc/terms/";
            const string dcmitype = "http://purl.org/dc/dcmitype/";
            const string xsi = "http://www.w3.org/2001/XMLSchema-instance";
            writer.WriteStartDocument();
            writer.WriteStartElement("cp", "coreProperties", cp);
            writer.WriteAttributeString("xmlns", "dc", null, dc);
            writer.WriteAttributeString("xmlns", "dcterms", null, dcterms);
            writer.WriteAttributeString("xmlns", "dcmitype", null, dcmitype);
            writer.WriteAttributeString("xmlns", "xsi", null, xsi);
            writer.WriteElementString("dc", "title", dc, metadata.Title);
            writer.WriteElementString("dc", "creator", dc, "StoryForge");
            writer.WriteElementString("cp", "lastModifiedBy", cp, "StoryForge");
            WriteW3cdtf(writer, "created", dcterms, xsi, timestamp);
            WriteW3cdtf(writer, "modified", dcterms, xsi, timestamp);
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        var extended = document.AddExtendedFilePropertiesPart();
        using (var stream = extended.GetStream(FileMode.Create, FileAccess.Write))
        using (var writer = XmlWriter.Create(stream, XmlSettings()))
        {
            const string ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
            writer.WriteStartDocument();
            writer.WriteStartElement("Properties", ep);
            writer.WriteElementString("Application", ep, "StoryForge Reporting");
            writer.WriteElementString("Company", ep, metadata.OrganizationLabel);
            writer.WriteElementString("DocSecurity", ep, "0");
            writer.WriteElementString("ScaleCrop", ep, "false");
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
    }

    public static void AddStyles(
        MainDocumentPart mainPart,
        string font,
        string primaryColor,
        int baseHalfPoints)
    {
        var part = mainPart.AddNewPart<StyleDefinitionsPart>();
        var styles = new W.Styles(
            new W.DocDefaults(
                new W.RunPropertiesDefault(
                    new W.RunPropertiesBaseStyle(
                        new W.RunFonts
                        {
                            Ascii = font,
                            HighAnsi = font,
                            EastAsia = font,
                            ComplexScript = font,
                        },
                        new W.Color { Val = BaseColor },
                        HalfPointSize(baseHalfPoints))),
                new W.ParagraphPropertiesDefault(
                    new W.ParagraphPropertiesBaseStyle(
                        new W.SpacingBetweenLines
                        {
                            After = "120",
                            Line = "276",
                            LineRule = W.LineSpacingRuleValues.Auto,
                        }))),
            new W.Style(
                new W.StyleName { Val = "Normal" },
                new W.StyleParagraphProperties(
                    new W.SpacingBetweenLines
                    {
                        After = "120",
                        Line = "276",
                        LineRule = W.LineSpacingRuleValues.Auto,
                    }),
                new W.StyleRunProperties(
                    new W.RunFonts
                    {
                        Ascii = font,
                        HighAnsi = font,
                        EastAsia = font,
                        ComplexScript = font,
                    },
                    new W.Color { Val = BaseColor },
                    HalfPointSize(baseHalfPoints)))
            {
                Type = W.StyleValues.Paragraph,
                StyleId = "Normal",
                Default = true,
            });

        for (var level = 1; level <= 6; level++)
        {
            var halfPoints = level switch
            {
                1 => 32,
                2 => 28,
                3 => 24,
                _ => baseHalfPoints + 2,
            };
            styles.Append(new W.Style(
                new W.StyleName { Val = $"Heading {level}" },
                new W.BasedOn { Val = "Normal" },
                new W.NextParagraphStyle { Val = "Normal" },
                new W.StyleParagraphProperties(
                    new W.KeepNext(),
                    new W.SpacingBetweenLines
                    {
                        Before = level <= 2 ? "300" : "200",
                        After = "120",
                    }),
                new W.StyleRunProperties(
                    new W.Bold(),
                    new W.Color { Val = primaryColor },
                    HalfPointSize(halfPoints)))
            {
                Type = W.StyleValues.Paragraph,
                StyleId = $"Heading{level}",
            });
        }

        part.Styles = styles;
    }

    public static W.FontSize HalfPointSize(int halfPoints) =>
        new() { Val = halfPoints.ToString(CultureInfo.InvariantCulture) };

    private static XmlWriterSettings XmlSettings() =>
        new()
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            CloseOutput = false,
        };

    private static void WriteW3cdtf(
        XmlWriter writer,
        string name,
        string dcterms,
        string xsi,
        string value)
    {
        writer.WriteStartElement("dcterms", name, dcterms);
        writer.WriteAttributeString("xsi", "type", xsi, "dcterms:W3CDTF");
        writer.WriteString(value);
        writer.WriteEndElement();
    }
}
