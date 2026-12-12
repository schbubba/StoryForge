using System.Text.RegularExpressions;

namespace StoryForge.Core.Workflows;

/// <summary>Identifier and version rules shared by workflow contracts.</summary>
public static class WorkflowContractRules
{
    private static readonly Regex TypeIdPattern = new(
        "^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex VersionPattern = new(
        "^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex FieldNamePattern = new(
        "^[A-Za-z_][A-Za-z0-9_-]*$",
        RegexOptions.CultureInvariant);

    /// <summary>True for a lowercase package, model or step id.</summary>
    public static bool IsSlug(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Length <= WorkflowPackageConstants.MaxIdLength
            && value.All(character => char.IsAsciiLetterLower(character)
                || char.IsAsciiDigit(character)
                || character == '-')
            && value[0] != '-'
            && value[^1] != '-'
            && !value.Contains("--", StringComparison.Ordinal);
    }

    /// <summary>True for a dotted lowercase step-type or capability id.</summary>
    public static bool IsTypeId(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Length <= WorkflowPackageConstants.MaxIdLength
            && TypeIdPattern.IsMatch(value);
    }

    /// <summary>True for a major.minor.patch version with an optional suffix.</summary>
    public static bool IsVersion(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && VersionPattern.IsMatch(value);
    }

    /// <summary>True for a data-model or configuration field name.</summary>
    public static bool IsFieldName(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Length <= 64
            && FieldNamePattern.IsMatch(value);
    }
}
