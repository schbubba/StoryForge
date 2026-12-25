namespace StoryForge.Reporting;

public sealed record ReportRendererCapabilities(
    string RendererId,
    string RendererVersion,
    string Format,
    IReadOnlySet<string> SupportedBlocks);

public sealed record RenderResult(
    byte[] Bytes,
    string MediaType,
    string FileName,
    IReadOnlyList<string> Warnings,
    string CanonicalContentDescriptor);

/// <summary>
/// Renderer-neutral contract. Renderers receive no database, vault, HTTP client
/// or filesystem path and must reject unknown blocks and invalid models.
/// </summary>
public interface IReportRenderer
{
    string RendererId { get; }

    string RendererVersion { get; }

    string Format { get; }

    IReadOnlySet<string> SupportedBlocks { get; }

    RenderResult Render(ReportDocumentModel model, ReportTemplateBinding template);
}

/// <summary>Optional renderer contract for adapters that can cancel a running render.</summary>
public interface ICancellableReportRenderer : IReportRenderer
{
    RenderResult Render(
        ReportDocumentModel model,
        ReportTemplateBinding template,
        CancellationToken cancellationToken);
}

public static class ReportRendererExtensions
{
    public static ReportRendererCapabilities GetCapabilities(this IReportRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return new ReportRendererCapabilities(
            renderer.RendererId,
            renderer.RendererVersion,
            renderer.Format,
            renderer.SupportedBlocks);
    }
}
