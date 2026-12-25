using System.Text;

namespace StoryForge.Reporting.Renderers;

/// <summary>
/// PDF adapter for reports. It owns only canonical-model-to-HTML conversion and
/// PDF metadata normalization. Playwright and Chromium run in a separate child
/// process through <see cref="IPdfRenderTransport"/>; this renderer performs no
/// filesystem, network or permission checks and never starts a process itself.
/// </summary>
public sealed class PdfReportRenderer : ICancellableReportRenderer
{
    public const string Id = "pdf.playwright";
    public const string Version = "1.0.0+playwright.1.66.1+chromium.161.0.8219.4";
    public const string PlaywrightPackageVersion = "1.66.1";
    public const string ChromiumVersion = "161.0.8219.4";
    public const string ChromiumRevision = "1260";

    private static readonly IReadOnlySet<string> Blocks =
        new HashSet<string>(ReportBlockKinds.All, StringComparer.Ordinal);

    private readonly IPdfRenderTransport _transport;
    private readonly TimeSpan _timeout;

    public PdfReportRenderer(IPdfRenderTransport transport, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
        _timeout = timeout ?? TimeSpan.FromSeconds(ReportingLimits.RenderTimeoutSeconds);
        if (_timeout <= TimeSpan.Zero
            || _timeout > TimeSpan.FromSeconds(ReportingLimits.RenderTimeoutSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                $"PDF render timeout must be within {ReportingLimits.RenderTimeoutSeconds} seconds.");
        }
    }

    public string RendererId => Id;

    public string RendererVersion => Version;

    public string Format => ReportFormats.Pdf;

    public IReadOnlySet<string> SupportedBlocks => Blocks;

    public RenderResult Render(ReportDocumentModel model, ReportTemplateBinding template) =>
        Render(model, template, CancellationToken.None);

    public RenderResult Render(
        ReportDocumentModel model,
        ReportTemplateBinding template,
        CancellationToken cancellationToken)
    {
        ReportRenderSupport.ValidateDocument(model, template, this);
        try
        {
            var warnings = new List<string>();
            var document = new PdfReportHtmlBuilder(model, template.Template, warnings).Build();
            PdfHtmlSafety.Validate(document.Html);
            PdfHtmlSafety.Validate(document.HeaderTemplate);
            PdfHtmlSafety.Validate(document.FooterTemplate);
            var job = new PdfRenderJob(
                document.Html,
                document.HeaderTemplate,
                document.FooterTemplate,
                document.PageSize,
                document.Orientation,
                document.MarginTopMm,
                document.MarginRightMm,
                document.MarginBottomMm,
                document.MarginLeftMm);
            var bytes = _transport.Render(job, _timeout, cancellationToken);
            if (!IsPdf(bytes))
            {
                throw new ReportingValidationException(
                    "The PDF renderer returned an invalid document.",
                    ReportingErrorCodes.RendererFailed);
            }

            var normalized = PdfMetadataNormalizer.Normalize(bytes, model.Metadata.AsOf);
            return ReportRenderSupport.BuildRawResult(this, model, normalized, warnings);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not ReportingException
            and not OutOfMemoryException
            and not StackOverflowException)
        {
            throw ReportRenderSupport.WrapFailure(ReportFormats.Pdf, exception);
        }
    }

    private static bool IsPdf(byte[] bytes) =>
        bytes.Length >= 5
        && bytes[0] == (byte)'%'
        && bytes[1] == (byte)'P'
        && bytes[2] == (byte)'D'
        && bytes[3] == (byte)'F'
        && bytes[4] == (byte)'-'
        && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-";
}
