using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace StoryForge.Reporting.Renderers;

internal enum ReportImageKind
{
    Png,
    Jpeg,
}

internal sealed record ReportResolvedAsset(ReportDocumentAsset Asset, ReportImageKind Kind);

internal static class ReportRenderSupport
{
    public const string FailedCode = "report.renderer.failed";
    public const string UnsupportedMediaCode = "report.renderer.unsupported-media";
    public const string InvalidImageCode = "report.renderer.invalid-image";
    public const string InvalidFormatCode = "report.renderer.invalid-format";
    public const string MissingAssetCode = "report.renderer.asset-missing";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static void ValidateDocument(
        ReportDocumentModel model,
        ReportTemplateBinding template,
        IReportRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(template);

        ReportCompatibilityValidator.ValidateTemplateBinding(template);
        var capabilities = renderer.GetCapabilities();
        ReportCompatibilityValidator.ValidateRenderer(model, capabilities);

        var disallowed = model.Sections
            .Select(section => section.Kind)
            .Distinct(StringComparer.Ordinal)
            .Where(kind => !template.Template.AllowedBlocks.Contains(kind, StringComparer.Ordinal))
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToArray();
        if (disallowed.Length > 0)
        {
            throw new ReportingValidationException(
                $"Template does not allow blocks: {string.Join(", ", disallowed)}.",
                "report.template.block-not-allowed");
        }
    }

    public static string PrimaryFont(ReportTemplate template)
    {
        foreach (var family in template.Typography.FontFamilies)
        {
            if (!ReportValidationHelpers.IsGenericFontFallback(family))
            {
                return family;
            }
        }

        return template.Typography.FontFamilies[^1].ToLowerInvariant() switch
        {
            "serif" => "Times New Roman",
            "monospace" => "Courier New",
            _ => "Arial",
        };
    }

    public static string Color(ReportTemplate template, string token, string fallback)
    {
        if (template.Typography.Colors is not null
            && template.Typography.Colors.TryGetValue(token, out var value)
            && value is not null)
        {
            return NormalizeHex(value, fallback);
        }

        return fallback;
    }

    public static string NormalizeHex(string value, string fallback = "1F2937")
    {
        var text = value.Trim().TrimStart('#');
        if (text.Length == 8)
        {
            text = text[..6];
        }

        if (text.Length != 6 || !text.All(Uri.IsHexDigit))
        {
            return fallback;
        }

        return text.ToUpperInvariant();
    }

    public static ReportResolvedAsset RequireAsset(
        ReportDocumentModel model,
        string assetId,
        string field)
    {
        var asset = model.Assets.FirstOrDefault(
            item => string.Equals(item.Id, assetId, StringComparison.Ordinal));
        if (asset is null)
        {
            throw new ReportingValidationException(
                $"{field} references unknown asset '{assetId}'.",
                MissingAssetCode);
        }

        return ClassifyAsset(asset);
    }

    public static ReportResolvedAsset ClassifyAsset(ReportDocumentAsset asset)
    {
        if (string.Equals(asset.MediaType, "image/png", StringComparison.Ordinal))
        {
            if (IsValidPng(asset.Content))
            {
                return new ReportResolvedAsset(asset, ReportImageKind.Png);
            }

            throw InvalidImage(asset, "is not a valid PNG image");
        }

        if (string.Equals(asset.MediaType, "image/jpeg", StringComparison.Ordinal))
        {
            if (IsValidJpeg(asset.Content))
            {
                return new ReportResolvedAsset(asset, ReportImageKind.Jpeg);
            }

            throw InvalidImage(asset, "is not a valid JPEG image");
        }

        throw new ReportingValidationException(
            $"Asset '{asset.Id}' media type '{asset.MediaType}' is not supported by this renderer.",
            UnsupportedMediaCode);
    }

    public static void AddTableTruncationWarning(
        ICollection<string> warnings,
        ReportTableBlock table)
    {
        if (!table.Truncated)
        {
            return;
        }

        var label = string.IsNullOrWhiteSpace(table.Title) ? "Table" : table.Title;
        warnings.Add(
            $"Table '{label}' was truncated: showing {table.Rows.Count} of {table.TotalRowCount} rows.");
    }

    public static void AddChartFallbackWarning(
        ICollection<string> warnings,
        ReportChartBlock chart)
    {
        var label = string.IsNullOrWhiteSpace(chart.Title) ? "Chart" : chart.Title;
        warnings.Add($"Chart '{label}' rendered as a data table.");
    }

    public static string SafeFileName(ReportDocumentModel model, string format)
    {
        var builder = new StringBuilder();
        foreach (var character in model.Metadata.Title.ToLowerInvariant())
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(character);
            }
            else if (character is ' ' or '-' or '_' && builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            slug = "report";
        }

        if (slug.Length > 80)
        {
            slug = slug[..80].Trim('-');
        }

        return $"{slug}-v{model.Metadata.ReportVersion.ToString(CultureInfo.InvariantCulture)}.{format}";
    }

    public static RenderResult BuildResult(
        IReportRenderer renderer,
        ReportDocumentModel model,
        byte[] bytes,
        IReadOnlyCollection<string> warnings)
    {
        var descriptor =
            $"sha256:{CanonicalPackageDigest(bytes)};renderer={renderer.RendererId}@{renderer.RendererVersion}";
        return BuildValidatedResult(renderer, model, bytes, warnings, descriptor);
    }

    /// <summary>
    /// Builds a result for byte-deterministic formats such as PDF, where the
    /// adapter normalizes volatile metadata before hashing the raw bytes.
    /// </summary>
    public static RenderResult BuildRawResult(
        IReportRenderer renderer,
        ReportDocumentModel model,
        byte[] bytes,
        IReadOnlyCollection<string> warnings)
    {
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var descriptor =
            $"sha256:{digest};renderer={renderer.RendererId}@{renderer.RendererVersion}";
        return BuildValidatedResult(renderer, model, bytes, warnings, descriptor);
    }

    private static RenderResult BuildValidatedResult(
        IReportRenderer renderer,
        ReportDocumentModel model,
        byte[] bytes,
        IReadOnlyCollection<string> warnings,
        string descriptor)
    {
        if (bytes.Length > ReportingLimits.MaxOutputBytes)
        {
            throw new ReportingValidationException(
                $"Rendered output exceeds the {ReportingLimits.MaxOutputBytes} byte cap.",
                "report.limit.exceeded");
        }

        var result = new RenderResult(
            bytes,
            ReportFormats.MediaType(renderer.Format)!,
            SafeFileName(model, renderer.Format),
            warnings.ToArray(),
            descriptor);
        return ReportCompatibilityValidator.ValidateRenderResult(
            result,
            renderer.GetCapabilities());
    }

    /// <summary>
    /// Digests an OOXML package by sorted entry name and content. ZIP timestamps,
    /// entry order and compression are ignored, matching the D2 canonical
    /// equivalence rule for XLSX and DOCX.
    /// </summary>
    public static string CanonicalPackageDigest(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in archive.Entries
                     .Where(item => !string.IsNullOrEmpty(item.Name))
                     .OrderBy(item => item.FullName, StringComparer.Ordinal))
        {
            var name = Encoding.UTF8.GetBytes(entry.FullName);
            hash.AppendData(name);
            hash.AppendData([0]);

            using var entryStream = entry.Open();
            using var buffer = new MemoryStream();
            entryStream.CopyTo(buffer);
            var content = buffer.ToArray();
            var length = Encoding.UTF8.GetBytes(
                content.Length.ToString(CultureInfo.InvariantCulture));
            hash.AppendData(length);
            hash.AppendData([0]);
            hash.AppendData(content);
            hash.AppendData([0]);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static ReportingValidationException WrapFailure(string format, Exception exception) =>
        new(
            $"The {format} renderer failed to build the document ({exception.GetType().Name}).",
            FailedCode);

    private static bool IsValidPng(byte[] content) =>
        content.Length >= 33
        && StartsWith(content, PngSignature)
        && MatchesAscii(content, 12, "IHDR")
        && MatchesAscii(content, content.Length - 8, "IEND");

    private static bool IsValidJpeg(byte[] content) =>
        content.Length >= 4
        && content[0] == 0xFF
        && content[1] == 0xD8
        && content[^2] == 0xFF
        && content[^1] == 0xD9;

    private static bool MatchesAscii(byte[] content, int offset, string token)
    {
        if (offset < 0 || offset + token.Length > content.Length)
        {
            return false;
        }

        for (var index = 0; index < token.Length; index++)
        {
            if (content[offset + index] != (byte)token[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWith(byte[] content, byte[] prefix)
    {
        if (content.Length < prefix.Length)
        {
            return false;
        }

        for (var index = 0; index < prefix.Length; index++)
        {
            if (content[index] != prefix[index])
            {
                return false;
            }
        }

        return true;
    }

    private static ReportingValidationException InvalidImage(
        ReportDocumentAsset asset,
        string reason) =>
        new($"Asset '{asset.Id}' {reason}.", InvalidImageCode);
}
