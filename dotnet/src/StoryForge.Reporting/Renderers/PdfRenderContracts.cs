namespace StoryForge.Reporting.Renderers;

/// <summary>
/// One PDF render request sent to the isolated child worker. The HTML is
/// generated from the validated canonical model and template; the worker
/// rejects any non-data URL or active content before loading it.
/// </summary>
public sealed record PdfRenderJob(
    string Html,
    string HeaderTemplate,
    string FooterTemplate,
    string PageSize,
    string Orientation,
    decimal MarginTopMm,
    decimal MarginRightMm,
    decimal MarginBottomMm,
    decimal MarginLeftMm);

/// <summary>
/// Host-owned boundary that converts a safe HTML document into PDF bytes.
/// The production implementation runs Playwright/Chromium in a separate
/// process tree with timeout, memory and output limits.
/// </summary>
public interface IPdfRenderTransport
{
    byte[] Render(
        PdfRenderJob job,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}
