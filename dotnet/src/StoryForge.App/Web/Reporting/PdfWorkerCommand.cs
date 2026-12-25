using System.Text.Json;
using Microsoft.Playwright;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Hidden child-process entry point for PDF rendering. It receives only a job
/// file and an output file, disables JavaScript and network access in the
/// browser context, refuses non-data URLs, and exits non-zero on any failure.
/// </summary>
internal static class PdfWorkerCommand
{
    private const long MaxInputBytes = 128L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public static async Task<int> RunAsync(string[] args, TextWriter error)
    {
        var parsed = Parse(args);
        if (parsed is null)
        {
            await error.WriteLineAsync(
                    "Usage: reporting-pdf-worker --input <job.json> --output <output.pdf>")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            await RenderAsync(parsed.Value.Input, parsed.Value.Output)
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
            await error.WriteLineAsync($"The PDF renderer failed ({exception.GetType().Name}).")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task RenderAsync(string inputPath, string outputPath)
    {
        var input = new FileInfo(inputPath);
        if (!input.Exists || input.Length <= 0 || input.Length > MaxInputBytes)
        {
            throw new ReportingValidationException(
                "The PDF render job is missing or too large.",
                ReportingErrorCodes.RendererFailed);
        }

        var payload = await File.ReadAllBytesAsync(inputPath).ConfigureAwait(false);
        var job = JsonSerializer.Deserialize<PdfRenderJob>(payload, JsonOptions)
            ?? throw new ReportingValidationException(
                "The PDF render job is invalid.",
                ReportingErrorCodes.RendererFailed);
        PdfHtmlSafety.Validate(job.Html);
        PdfHtmlSafety.Validate(job.HeaderTemplate);
        PdfHtmlSafety.Validate(job.FooterTemplate);

        using var playwright = await Playwright.CreateAsync().ConfigureAwait(false);
        await using var browser = await LaunchAsync(playwright).ConfigureAwait(false);
        await using var context = await CreateContextAsync(browser).ConfigureAwait(false);
        var page = await context.NewPageAsync().ConfigureAwait(false);
        page.SetDefaultTimeout(45000);
        await page.SetContentAsync(
                job.Html,
                new PageSetContentOptions
                {
                    WaitUntil = WaitUntilState.Load,
                    Timeout = 45000,
                })
            .ConfigureAwait(false);
        var pdf = await page.PdfAsync(
                new PagePdfOptions
                {
                    Format = job.PageSize,
                    Landscape = string.Equals(
                        job.Orientation,
                        "landscape",
                        StringComparison.Ordinal),
                    PrintBackground = true,
                    PreferCSSPageSize = true,
                    DisplayHeaderFooter = true,
                    HeaderTemplate = job.HeaderTemplate,
                    FooterTemplate = job.FooterTemplate,
                    Margin = new Margin
                    {
                        Top = Mm(job.MarginTopMm),
                        Right = Mm(job.MarginRightMm),
                        Bottom = Mm(job.MarginBottomMm),
                        Left = Mm(job.MarginLeftMm),
                    },
                })
            .ConfigureAwait(false);
        if (pdf.Length <= 0 || pdf.Length > ReportingLimits.MaxOutputBytes)
        {
            throw new ReportingValidationException(
                "Rendered output exceeds the output cap.",
                "report.limit.exceeded");
        }

        await File.WriteAllBytesAsync(outputPath, pdf).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the same isolated browser context against arbitrary probe HTML and
    /// returns the resulting DOM plus the script attribute marker. Tests use it
    /// to prove that network, file and script access stay blocked inside the
    /// real Chromium context.
    /// </summary>
    internal static async Task<(string Content, string? ScriptMarker)> IsolationProbeAsync(string html)
    {
        using var playwright = await Playwright.CreateAsync().ConfigureAwait(false);
        await using var browser = await LaunchAsync(playwright).ConfigureAwait(false);
        await using var context = await CreateContextAsync(browser).ConfigureAwait(false);
        var page = await context.NewPageAsync().ConfigureAwait(false);
        page.SetDefaultTimeout(45000);
        await page.SetContentAsync(
                html,
                new PageSetContentOptions
                {
                    WaitUntil = WaitUntilState.Load,
                    Timeout = 45000,
                })
            .ConfigureAwait(false);
        return (
            await page.ContentAsync().ConfigureAwait(false),
            await page.GetAttributeAsync("body", "data-script-probe").ConfigureAwait(false));
    }

    private static Task<IBrowser> LaunchAsync(IPlaywright playwright) =>
        playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions
            {
                Headless = true,
                Args =
                [
                    "--disable-gpu",
                    "--disable-extensions",
                    "--disable-background-networking",
                    "--disable-component-update",
                    "--disable-default-apps",
                    "--disable-sync",
                    "--no-first-run",
                    "--metrics-recording-only",
                    "--mute-audio",
                    "--hide-scrollbars",
                ],
            });

    private static async Task<IBrowserContext> CreateContextAsync(IBrowser browser)
    {
        var context = await browser.NewContextAsync(
                new BrowserNewContextOptions
                {
                    JavaScriptEnabled = false,
                    Offline = true,
                    ServiceWorkers = ServiceWorkerPolicy.Block,
                    AcceptDownloads = false,
                    Locale = "en-US",
                    TimezoneId = "UTC",
                })
            .ConfigureAwait(false);
        foreach (var pattern in new[]
                 {
                     "http://**",
                     "https://**",
                     "file://**",
                     "ws://**",
                     "wss://**",
                     "ftp://**",
                 })
        {
            await context.RouteAsync(pattern, route => route.AbortAsync())
                .ConfigureAwait(false);
        }

        return context;
    }

    private static string Mm(decimal value) =>
        $"{value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}mm";

    private static (string Input, string Output)? Parse(string[] args)
    {
        string? input = null;
        string? output = null;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--input" && index + 1 < args.Length && input is null)
            {
                input = args[++index];
            }
            else if (args[index] == "--output" && index + 1 < args.Length && output is null)
            {
                output = args[++index];
            }
            else
            {
                return null;
            }
        }

        return string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output)
            ? null
            : (input, output);
    }
}
