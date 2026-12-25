using System.Security.Cryptography;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Hidden smoke-test command that renders a tiny self-contained PDF through
/// the real PDF report renderer, worker and pinned Chromium build. It proves
/// the packaged apphost, Playwright driver, browser and metadata normalization
/// work after packaging.
/// </summary>
internal static class PdfSelfTestCommand
{
    private static readonly DateTimeOffset AsOf =
        new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        string? dataDirectory = null;
        string? outputPath = null;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--data" && index + 1 < args.Length && dataDirectory is null)
            {
                dataDirectory = args[++index];
            }
            else if (args[index] == "--out" && index + 1 < args.Length && outputPath is null)
            {
                outputPath = args[++index];
            }
            else
            {
                await error.WriteLineAsync(
                        "Usage: reporting-pdf-self-test --data <dir> [--out <pdf>]")
                    .ConfigureAwait(false);
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            await error.WriteLineAsync(
                    "Usage: reporting-pdf-self-test --data <dir> [--out <pdf>]")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            var template = new ReportTemplate(
                ReportingSchemaVersions.Template,
                "org_local",
                "pdf-self-test",
                1,
                ReportDefinitionStatuses.Published,
                "PDF self-test",
                new ReportPageSettings(
                    ReportPageSizes.A4,
                    ReportOrientations.Portrait,
                    MarginTopMm: 15,
                    MarginRightMm: 15,
                    MarginBottomMm: 15,
                    MarginLeftMm: 15),
                new ReportTypography(["Segoe UI", "Arial", "sans-serif"], 12),
                HeaderText: "StoryForge PDF self-test",
                FooterText: "StoryForge PDF self-test",
                LogoAssetId: null,
                AllowedBlocks: [ReportBlockKinds.Heading, ReportBlockKinds.Paragraph]);
            var model = new ReportDocumentModel(
                ReportingSchemaVersions.DocumentModel,
                new ReportDocumentMetadata(
                    "StoryForge PDF self-test",
                    "Packaged PDF renderer self-test",
                    "StoryForge",
                    null,
                    AsOf.AddMinutes(5),
                    AsOf,
                    "UTC",
                    "en-US",
                    "pdf-self-test",
                    1,
                    template.TemplateKey,
                    template.Version,
                    PdfReportRenderer.Id,
                    PdfReportRenderer.Version,
                    ReportFormats.Pdf,
                    ReportSensitivities.Internal),
                [
                    new ReportHeadingBlock("StoryForge PDF self-test", 1),
                    new ReportParagraphBlock(
                        "This document verifies the packaged Playwright worker, "
                        + "Chromium headless shell and report PDF renderer."),
                ],
                []);
            var renderer = new PdfReportRenderer(
                new ProcessPdfTransport(dataDirectory),
                TimeSpan.FromSeconds(ReportingLimits.RenderTimeoutSeconds));
            var result = renderer.Render(
                model,
                new ReportTemplateBinding(template.TemplateKey, template.Version, template));
            var bytes = result.Bytes;
            if (bytes.Length < 5
                || bytes[0] != (byte)'%'
                || bytes[1] != (byte)'P'
                || bytes[2] != (byte)'D'
                || bytes[3] != (byte)'F'
                || bytes[4] != (byte)'-')
            {
                await error.WriteLineAsync("The PDF renderer returned an invalid document.")
                    .ConfigureAwait(false);
                return 3;
            }

            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                await File.WriteAllBytesAsync(outputPath, bytes).ConfigureAwait(false);
            }

            var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            await output.WriteLineAsync(
                    $"PDF self-test passed: bytes={bytes.Length} sha256={sha256} "
                    + $"renderer={PdfReportRenderer.Id}@{PdfReportRenderer.Version}")
                .ConfigureAwait(false);
            return 0;
        }
        catch (ReportingException exception)
        {
            await error.WriteLineAsync(exception.Code).ConfigureAwait(false);
            return 3;
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync($"PDF self-test failed ({exception.GetType().Name}).")
                .ConfigureAwait(false);
            return 3;
        }
    }
}
