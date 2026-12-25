using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;

namespace StoryForge.Reporting.Renderers;

/// <summary>
/// Open XML SDK adapter for DOCX reports. It receives only the canonical model
/// and template binding, adds no external relationships or auto-updating fields,
/// and performs no data access, network access or permission checks.
/// </summary>
public sealed class DocxReportRenderer : IReportRenderer
{
    public const string Id = "docx.openxml";
    public const string Version = "1.0.0+openxml.3.5.1";
    public const string LibraryId = "DocumentFormat.OpenXml";
    public const string LibraryVersion = "3.5.1";

    private static readonly IReadOnlySet<string> Blocks =
        new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal);

    public string RendererId => Id;

    public string RendererVersion => Version;

    public string Format => ReportFormats.Docx;

    public IReadOnlySet<string> SupportedBlocks => Blocks;

    public RenderResult Render(ReportDocumentModel model, ReportTemplateBinding template)
    {
        ReportRenderSupport.ValidateDocument(model, template, this);
        try
        {
            var warnings = new List<string>();
            using var stream = new MemoryStream();
            using (var document = WordprocessingDocument.Create(
                       stream,
                       WordprocessingDocumentType.Document))
            {
                var builder = new DocxDocumentBuilder(
                    document,
                    model,
                    template.Template,
                    warnings);
                builder.Build();
                builder.WritePackageProperties(model.Metadata);
            }

            var normalized = ReportPackageNormalizer.Normalize(
                stream.ToArray(),
                model.Metadata.AsOf);
            return ReportRenderSupport.BuildResult(this, model, normalized, warnings);
        }
        catch (Exception exception) when (exception is not ReportingException
            and not OutOfMemoryException
            and not StackOverflowException)
        {
            throw ReportRenderSupport.WrapFailure(ReportFormats.Docx, exception);
        }
    }
}
