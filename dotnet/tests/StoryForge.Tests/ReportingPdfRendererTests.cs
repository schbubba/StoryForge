using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using StoryForge.App.Web.Reporting;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.Tests;

public sealed class ReportingPdfRendererTests
{
    private static readonly byte[] SamplePdf = BuildSamplePdf(
        "D:20261225101010+00'00'",
        "D:20261225101011+00'00'");

    [Fact]
    public void Pdf_renderer_normalizes_metadata_and_is_byte_deterministic()
    {
        var template = ReportingRendererTestSupport.Template();
        var model = ReportingRendererTestSupport.Model(ReportFormats.Pdf, template);
        var counter = 0;
        var transport = new FakeTransport(() => BuildSamplePdf(
            counter++ == 0
                ? "D:20261225101010+00'00'"
                : "D:20261225202020+00'00'",
            "D:20261225101011+00'00'"));
        var renderer = new PdfReportRenderer(transport);

        var first = renderer.Render(model, ReportingRendererTestSupport.Binding(template));
        var second = renderer.Render(model, ReportingRendererTestSupport.Binding(template));

        Assert.Equal("application/pdf", first.MediaType);
        Assert.Equal("client-status-report-v2.pdf", first.FileName);
        Assert.Equal(first.Bytes, second.Bytes);
        Assert.Equal(first.CanonicalContentDescriptor, second.CanonicalContentDescriptor);
        var expectedHash = Convert.ToHexString(SHA256.HashData(first.Bytes)).ToLowerInvariant();
        Assert.StartsWith($"sha256:{expectedHash};", first.CanonicalContentDescriptor);
        Assert.Contains(
            $"renderer={PdfReportRenderer.Id}@{PdfReportRenderer.Version}",
            first.CanonicalContentDescriptor);
        var text = Encoding.Latin1.GetString(first.Bytes);
        Assert.Contains("D:20261225093000+00'00'", text);
        Assert.DoesNotContain("D:20261225101010", text);
        Assert.DoesNotContain("D:20261225202020", text);
        Assert.Contains(first.Warnings, warning => warning.Contains("truncated", StringComparison.Ordinal));
        Assert.Contains(first.Warnings, warning => warning == "Chart 'Trend' rendered as a data table.");
        ReportCompatibilityValidator.ValidateRenderResult(first, renderer.GetCapabilities());
    }

    [Fact]
    public void Pdf_renderer_escapes_content_and_builds_safe_templates()
    {
        var template = ReportingRendererTestSupport.Template();
        var model = ReportingRendererTestSupport.Model(
            ReportFormats.Pdf,
            template,
            [new ReportDocumentAsset("logo", "image/png", "Company logo", ReportingRendererTestSupport.PngBytes)],
            [
                new ReportHeadingBlock("Report <script>alert('x')</script>", 1),
                new ReportParagraphBlock("A & B \"quoted\"\nsecond line"),
                new ReportImageBlock("logo", "Company logo", "Logo <caption>"),
            ]);
        var transport = new FakeTransport(() => SamplePdf);
        var renderer = new PdfReportRenderer(transport);

        var result = renderer.Render(
            model,
            ReportingRendererTestSupport.Binding(template));

        Assert.NotNull(transport.LastJob);
        var job = transport.LastJob!;
        Assert.DoesNotContain("<script>", job.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", job.Html, StringComparison.Ordinal);
        Assert.Contains("A &amp; B &quot;quoted&quot;<br>second line", job.Html, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", job.Html, StringComparison.Ordinal);
        Assert.Contains("Acme header", job.HeaderTemplate, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", job.HeaderTemplate, StringComparison.Ordinal);
        Assert.Contains("Confidential footer", job.FooterTemplate, StringComparison.Ordinal);
        Assert.Contains("pageNumber", job.FooterTemplate, StringComparison.Ordinal);
        Assert.Equal("A4", job.PageSize);
        Assert.Equal("portrait", job.Orientation);
        PdfHtmlSafety.Validate(job.Html);
        PdfHtmlSafety.Validate(job.HeaderTemplate);
        PdfHtmlSafety.Validate(job.FooterTemplate);
        Assert.NotEmpty(result.Bytes);
    }

    [Fact]
    public void Pdf_html_safety_rejects_active_content_and_remote_urls()
    {
        var malicious =
            new[]
            {
                "<script>alert(1)</script>",
                "<iframe src=\"https://evil.example\"></iframe>",
                "<img src=\"https://evil.example/x.png\">",
                "<img src=\"file:///etc/passwd\">",
                "<a href=\"javascript:alert(1)\">x</a>",
                "<div onclick=\"alert(1)\">x</div>",
                "<style>@import url(https://evil.example/a.css);</style>",
                "<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">",
                "<form action=\"https://evil.example\"></form>",
                "<object data=\"https://evil.example\"></object>",
                "<link rel=\"stylesheet\" href=\"https://evil.example/a.css\">",
            };
        foreach (var html in malicious)
        {
            var exception = Assert.Throws<ReportingValidationException>(
                () => PdfHtmlSafety.Validate(html));
            Assert.Equal(ReportingErrorCodes.RendererInvalidHtml, exception.Code);
        }

        PdfHtmlSafety.Validate(
            "<!DOCTYPE html><html><head><style>body { color: #112233; }</style></head>"
            + "<body><img src=\"data:image/png;base64,AAAA\"></body></html>");
    }

    [Fact]
    public void Pdf_renderer_applies_landscape_letter_settings_and_maps_transport_failures()
    {
        var template = ReportingRendererTestSupport.Template(
            logoAssetId: null,
            pageSize: ReportPageSizes.Letter,
            orientation: ReportOrientations.Landscape);
        var model = ReportingRendererTestSupport.Model(
            ReportFormats.Pdf,
            template,
            [],
            [new ReportHeadingBlock("Landscape", 1)]);
        var transport = new FakeTransport(() => SamplePdf);
        var renderer = new PdfReportRenderer(transport);
        _ = renderer.Render(model, ReportingRendererTestSupport.Binding(template));
        Assert.Equal("Letter", transport.LastJob!.PageSize);
        Assert.Equal("landscape", transport.LastJob!.Orientation);
        Assert.Equal(18m, transport.LastJob!.MarginTopMm);
        Assert.Equal(18m, transport.LastJob!.MarginLeftMm);

        var badPdf = new PdfReportRenderer(new FakeTransport(() => [1, 2, 3, 4, 5]));
        Assert.Equal(
            ReportingErrorCodes.RendererFailed,
            Assert.Throws<ReportingValidationException>(() =>
                badPdf.Render(model, ReportingRendererTestSupport.Binding(template))).Code);

        var crashed = new PdfReportRenderer(new FakeTransport(
            () => throw new IOException("internal path")));
        Assert.Equal(
            ReportingErrorCodes.RendererFailed,
            Assert.Throws<ReportingValidationException>(() =>
                crashed.Render(model, ReportingRendererTestSupport.Binding(template))).Code);

        var timedOut = new PdfReportRenderer(new FakeTransport(
            () => throw new ReportingValidationException(
                "The report renderer timed out.",
                ReportingErrorCodes.RendererTimeout)));
        Assert.Equal(
            ReportingErrorCodes.RendererTimeout,
            Assert.Throws<ReportingValidationException>(() =>
                timedOut.Render(model, ReportingRendererTestSupport.Binding(template))).Code);

        var cancelled = new PdfReportRenderer(new FakeTransport(
            () => throw new OperationCanceledException()));
        Assert.Throws<OperationCanceledException>(() =>
            cancelled.Render(model, ReportingRendererTestSupport.Binding(template)));

        var oversized = new PdfReportRenderer(new FakeTransport(() =>
        {
            var bytes = new byte[ReportingLimits.MaxOutputBytes + 1];
            "%PDF-"u8.CopyTo(bytes);
            return bytes;
        }));
        Assert.Equal(
            "report.limit.exceeded",
            Assert.Throws<ReportingValidationException>(() =>
                oversized.Render(model, ReportingRendererTestSupport.Binding(template))).Code);
    }

    [Fact]
    public void Pdf_renderer_runs_through_the_isolated_worker_and_is_deterministic()
    {
        var template = ReportingRendererTestSupport.Template();
        var model = ReportingRendererTestSupport.Model(ReportFormats.Pdf, template);
        var data = Path.Combine(
            Path.GetTempPath(),
            "storyforge-pdf-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var renderer = new PdfReportRenderer(
                new ProcessPdfTransport(data),
                TimeSpan.FromSeconds(30));
            var first = renderer.Render(model, ReportingRendererTestSupport.Binding(template));
            var second = renderer.Render(model, ReportingRendererTestSupport.Binding(template));

            Assert.Equal(first.Bytes, second.Bytes);
            Assert.Equal(first.CanonicalContentDescriptor, second.CanonicalContentDescriptor);
            Assert.True(first.Bytes.Length > 1000);
            var text = Encoding.Latin1.GetString(first.Bytes);
            Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
            Assert.Contains("D:20261225093000+00'00'", text);
            Assert.DoesNotContain("/CreationDate (D:2026", text.Replace("D:20261225093000+00'00'", string.Empty, StringComparison.Ordinal));
            Assert.True(Directory.Exists(Path.Combine(data, "tmp", "reporting-pdf")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(
                Path.Combine(data, "tmp", "reporting-pdf")));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(data, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Pdf_renderer_enforces_worker_timeout_and_memory_limit_errors()
    {
        var template = ReportingRendererTestSupport.Template(logoAssetId: null);
        var model = ReportingRendererTestSupport.Model(
            ReportFormats.Pdf,
            template,
            [],
            [new ReportHeadingBlock("Worker", 1)]);
        var data = Path.Combine(
            Path.GetTempPath(),
            "storyforge-pdf-limits-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var tooShortTimeout = new PdfReportRenderer(
                new ProcessPdfTransport(
                    data,
                    appDirectory: null,
                    memoryLimitBytes: ReportingLimits.MaxPdfWorkerMemoryBytes),
                TimeSpan.FromMilliseconds(1));
            var timeout = Assert.Throws<ReportingValidationException>(() =>
                tooShortTimeout.Render(model, ReportingRendererTestSupport.Binding(template)));
            Assert.Equal(ReportingErrorCodes.RendererTimeout, timeout.Code);

            var tinyMemory = new PdfReportRenderer(
                new ProcessPdfTransport(
                    data,
                    appDirectory: null,
                    memoryLimitBytes: 1),
                TimeSpan.FromSeconds(30));
            var memory = Assert.Throws<ReportingValidationException>(() =>
                tinyMemory.Render(model, ReportingRendererTestSupport.Binding(template)));
            Assert.Equal(ReportingErrorCodes.RendererMemoryLimit, memory.Code);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(data, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Pdf_worker_context_blocks_network_file_and_script_access()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var hits = 0;
            using var cancellation = new CancellationTokenSource();
            var server = Task.Run(async () =>
            {
                try
                {
                    while (!cancellation.IsCancellationRequested)
                    {
                        using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                        Interlocked.Increment(ref hits);
                        var buffer = new byte[1024];
                        _ = await client.GetStream().ReadAsync(buffer, cancellation.Token);
                        var response = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nPROBE");
                        await client.GetStream().WriteAsync(response, cancellation.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            });
            var secret = "PDF_PROBE_SECRET_" + Guid.NewGuid().ToString("N");
            var secretPath = Path.Combine(
                Path.GetTempPath(),
                "storyforge-pdf-probe-" + Guid.NewGuid().ToString("N") + ".txt");
            await File.WriteAllTextAsync(secretPath, secret);
            try
            {
                var fileUrl = "file:///" + secretPath.Replace('\\', '/');
                var html =
                    "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>probe</title></head><body>"
                    + "<p>Isolation probe</p>"
                    + $"<img src=\"http://127.0.0.1:{port}/probe.png\">"
                    + $"<iframe src=\"http://127.0.0.1:{port}/frame\"></iframe>"
                    + $"<img src=\"{fileUrl}\">"
                    + "<script>document.body.setAttribute('data-script-probe','ran');</script>"
                    + "</body></html>";

                var (content, scriptMarker) = await PdfWorkerCommand.IsolationProbeAsync(html);

                Assert.Equal(0, Volatile.Read(ref hits));
                Assert.Null(scriptMarker);
                Assert.DoesNotContain(secret, content, StringComparison.Ordinal);
            }
            finally
            {
                cancellation.Cancel();
                listener.Stop();
                await server.WaitAsync(TimeSpan.FromSeconds(10));
                File.Delete(secretPath);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private static byte[] BuildSamplePdf(string created, string modified) =>
        Encoding.Latin1.GetBytes(
            "%PDF-1.4\n"
            + "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"
            + "2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n"
            + "3 0 obj\n<< /Title (Sample) /CreationDate (" + created + ")"
            + " /ModDate (" + modified + ") >>\nendobj\n%%EOF\n");

    private sealed class FakeTransport : IPdfRenderTransport
    {
        private readonly Func<byte[]> _factory;

        public FakeTransport(Func<byte[]> factory) => _factory = factory;

        public PdfRenderJob? LastJob { get; private set; }

        public byte[] Render(
            PdfRenderJob job,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastJob = job;
            return _factory();
        }
    }
}
