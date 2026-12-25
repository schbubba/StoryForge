using System.Text.RegularExpressions;

namespace StoryForge.Reporting;

/// <summary>Validation for stable reporting identifiers and versions.</summary>
public static partial class ReportingIdentifiers
{
    public const int MaxLength = 64;
    public const int MaxVersion = 1_000_000;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*(?:\\.[A-Za-z0-9_-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.+-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionTokenPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.:-]{0,199}$", RegexOptions.CultureInvariant)]
    private static partial Regex SourceIdPattern();

    public static bool IsValid(string? value) =>
        value is not null
        && value.Length > 0
        && value.Length <= MaxLength
        && string.Equals(value, value.Trim(), StringComparison.Ordinal)
        && IdentifierPattern().IsMatch(value);

    public static string Validate(
        string? value,
        string field,
        string code = "report.identifier.invalid")
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ReportingValidationException($"{field} is required.", code);
        }

        if (value.Length > MaxLength)
        {
            throw new ReportingValidationException(
                $"{field} must be at most {MaxLength} characters.",
                code);
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                $"{field} must not have surrounding whitespace.",
                code);
        }

        if (!IdentifierPattern().IsMatch(value))
        {
            throw new ReportingValidationException(
                $"{field} must start with a letter and contain only letters, digits, underscores, hyphens or dots.",
                code);
        }

        return value;
    }

    public static string ValidateSourceId(
        string? value,
        string field,
        string code = "report.identifier.invalid")
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ReportingValidationException($"{field} is required.", code);
        }

        if (value.Length > 200)
        {
            throw new ReportingValidationException(
                $"{field} must be at most 200 characters.",
                code);
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                $"{field} must not have surrounding whitespace.",
                code);
        }

        if (!SourceIdPattern().IsMatch(value))
        {
            throw new ReportingValidationException(
                $"{field} must start with a letter and contain only letters, digits, underscores, hyphens, dots or colons.",
                code);
        }

        return value;
    }

    public static string? Optional(
        string? value,
        string field,
        string code = "report.identifier.invalid")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Validate(value, field, code);
    }

    public static int ValidateVersion(
        int version,
        string field,
        string code = "report.version.invalid")
    {
        if (version < 1 || version > MaxVersion)
        {
            throw new ReportingValidationException(
                $"{field} must be between 1 and {MaxVersion}.",
                code);
        }

        return version;
    }

    public static string ValidateVersionToken(
        string? value,
        string field,
        string code = "report.version.invalid")
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > 64 || !VersionTokenPattern().IsMatch(trimmed))
        {
            throw new ReportingValidationException(
                $"{field} must be a bounded version token with letters, digits, dots, underscores, plus or hyphens.",
                code);
        }

        return trimmed;
    }
}
