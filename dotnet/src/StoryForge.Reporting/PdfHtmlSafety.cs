using System.Text.RegularExpressions;

namespace StoryForge.Reporting;

/// <summary>
/// Defense-in-depth validation for report HTML before it reaches Chromium.
/// The host builds this HTML from escaped data only, and the worker runs with
/// JavaScript and network access disabled. This check rejects active content
/// and any URL that is not an embedded data:image.
/// </summary>
public static class PdfHtmlSafety
{
    private static readonly Regex ForbiddenMarkup = new(
        @"<\s*(script|iframe|object|embed|link|base|form)\b|<\s*meta\b[^>]*http-equiv",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex EventAttribute = new(
        @"\son[a-z]+\s*=",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex UrlAttribute = new(
        @"(?:src|href)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex CssUrl = new(
        @"url\s*\(\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^)]*))\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex CssImport = new(
        @"@import\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public static void Validate(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            Reject();
        }

        if (ForbiddenMarkup.IsMatch(html!)
            || EventAttribute.IsMatch(html!)
            || CssImport.IsMatch(html!))
        {
            Reject();
        }

        foreach (Match match in UrlAttribute.Matches(html!))
        {
            if (!IsAllowedDataImage(match.Groups["value"].Value))
            {
                Reject();
            }
        }

        foreach (Match match in CssUrl.Matches(html!))
        {
            if (!IsAllowedDataImage(match.Groups["value"].Value))
            {
                Reject();
            }
        }
    }

    private static bool IsAllowedDataImage(string value)
    {
        var trimmed = value.Trim();
        const string Png = "data:image/png;base64,";
        const string Jpeg = "data:image/jpeg;base64,";
        if (trimmed.StartsWith(Png, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Length > Png.Length;
        }

        if (trimmed.StartsWith(Jpeg, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Length > Jpeg.Length;
        }

        return false;
    }

    private static void Reject() =>
        throw new ReportingValidationException(
            "The report renderer rejected unsafe report markup.",
            ReportingErrorCodes.RendererInvalidHtml);
}
