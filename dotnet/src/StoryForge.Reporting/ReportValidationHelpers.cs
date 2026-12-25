using System.Text.RegularExpressions;

namespace StoryForge.Reporting;

internal static partial class ReportValidationHelpers
{
    [GeneratedRegex("^#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();

    [GeneratedRegex("^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9 .-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex FontFamilyPattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotHashPattern();

    public static ReportingValidationException Invalid(
        string message,
        string code = "reporting.validation-failed") => new(message, code);

    public static string RequireText(
        string? value,
        int maxLength,
        string field,
        string code = "reporting.validation-failed",
        bool plain = false)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw Invalid($"{field} is required.", code);
        }

        if (text.Length > maxLength)
        {
            throw Invalid($"{field} must be at most {maxLength} characters.", code);
        }

        if (HasControlCharacters(text))
        {
            throw Invalid($"{field} must not contain control characters.", code);
        }

        if (plain && (text.Contains('<') || text.Contains('>')))
        {
            throw Invalid($"{field} must be plain text without markup.", code);
        }

        return text;
    }

    public static string? OptionalText(
        string? value,
        int maxLength,
        string field,
        string code = "reporting.validation-failed",
        bool plain = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireText(value, maxLength, field, code, plain);
    }

    public static string RequireDataText(
        string? value,
        int maxLength,
        string field,
        string code = "reporting.validation-failed")
    {
        var text = value ?? string.Empty;
        if (text.Length == 0)
        {
            throw Invalid($"{field} is required.", code);
        }

        if (text.Length > maxLength)
        {
            throw Invalid($"{field} must be at most {maxLength} characters.", code);
        }

        if (HasControlCharacters(text))
        {
            throw Invalid($"{field} must not contain control characters.", code);
        }

        return text;
    }

    public static string? OptionalDataText(
        string? value,
        int maxLength,
        string field,
        string code = "reporting.validation-failed")
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > maxLength)
        {
            throw Invalid($"{field} must be at most {maxLength} characters.", code);
        }

        if (HasControlCharacters(value))
        {
            throw Invalid($"{field} must not contain control characters.", code);
        }

        return value;
    }

    public static bool HasControlCharacters(string value) =>
        value.Any(character => char.IsControl(character)
            && character is not '\n' and not '\r' and not '\t');

    public static string RequireTimeZone(string? value, string field)
    {
        var zone = value?.Trim();
        if (string.IsNullOrEmpty(zone))
        {
            return "UTC";
        }

        if (zone.Length > 64 || !zone.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '_' or '+' or '-' or '.' or '/'))
        {
            throw Invalid($"{field} must be a bounded IANA time zone name.");
        }

        return zone;
    }

    public static string RequireLocale(string? value, string field)
    {
        var locale = value?.Trim() ?? string.Empty;
        if (locale.Length == 0 || !LocalePattern().IsMatch(locale))
        {
            throw Invalid($"{field} must be a bounded locale such as en or en-US.");
        }

        return locale;
    }

    public static string RequireColor(string? value, string field, string code)
    {
        var color = value?.Trim() ?? string.Empty;
        if (!ColorPattern().IsMatch(color))
        {
            throw Invalid($"{field} must be a six- or eight-digit hex color.", code);
        }

        return color;
    }

    private static readonly HashSet<string> GenericFontFallbacks = new(
        ["sans-serif", "serif", "monospace"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AllowedFontFamilies = new(
        [
            "Aptos",
            "Arial",
            "Arial Nova",
            "Calibri",
            "Calibri Light",
            "Cascadia Mono",
            "Courier",
            "Fira Sans",
            "IBM Plex Sans",
            "Inter",
            "Lato",
            "Open Sans",
            "Roboto",
            "Source Sans 3",
            "Times",
            "sans-serif",
            "serif",
            "monospace",
            "Cambria",
            "Consolas",
            "Courier New",
            "DejaVu Sans",
            "DejaVu Serif",
            "Georgia",
            "Helvetica",
            "Liberation Sans",
            "Liberation Serif",
            "Noto Sans",
            "Noto Serif",
            "Segoe UI",
            "Tahoma",
            "Times New Roman",
            "Trebuchet MS",
            "Verdana",
        ],
        StringComparer.OrdinalIgnoreCase);

    public static bool IsGenericFontFallback(string? value) =>
        value is not null && GenericFontFallbacks.Contains(value.Trim());

    public static string RequireFontFamily(string? value, string field, string code)
    {
        var family = value?.Trim() ?? string.Empty;
        if (family.Length == 0 || !FontFamilyPattern().IsMatch(family))
        {
            throw Invalid(
                $"{field} must be a simple font family name without CSS or URL syntax.",
                code);
        }

        if (!AllowedFontFamilies.Contains(family))
        {
            throw Invalid(
                $"{field} must name an approved safe font family.",
                code);
        }

        return family;
    }

    public static string RejectExternalReferences(string value, string field, string code)
    {
        var lower = value.ToLowerInvariant();
        if (lower.Contains("url(", StringComparison.Ordinal)
            || lower.Contains("http://", StringComparison.Ordinal)
            || lower.Contains("https://", StringComparison.Ordinal)
            || lower.Contains("javascript:", StringComparison.Ordinal)
            || lower.Contains("@import", StringComparison.Ordinal)
            || lower.Contains("data:", StringComparison.Ordinal)
            || lower.Contains("expression(", StringComparison.Ordinal))
        {
            throw Invalid(
                $"{field} must not contain URLs, CSS expressions or remote resource references.",
                code);
        }

        return value;
    }

    public static string? OptionalSnapshotHash(string? value, string field)
    {
        if (value is null)
        {
            return null;
        }

        if (!SnapshotHashPattern().IsMatch(value))
        {
            throw Invalid($"{field} must be a lowercase SHA-256 hex digest.");
        }

        return value;
    }
}
