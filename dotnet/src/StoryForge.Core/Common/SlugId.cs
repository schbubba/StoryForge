using System.Text.RegularExpressions;

namespace StoryForge.Core.Common;

/// <summary>Validation shared by project and hierarchy identifiers.</summary>
internal static class SlugId
{
    internal const int MaxLength = 64;

    private static readonly Regex Pattern = new(
        "^[a-z0-9](?:[a-z0-9-]{0,62}[a-z0-9])?$",
        RegexOptions.CultureInvariant);

    /// <summary>Validates and trims a required lowercase slug.</summary>
    internal static string Validate(string id, string parameter, string name)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException($"{name} is required.", parameter);
        }

        var trimmed = id.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {MaxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        if (!Pattern.IsMatch(trimmed))
        {
            throw new ArgumentException(
                $"{name} must contain only lowercase letters, digits and hyphens, "
                + "and must start and end with a letter or digit.",
                parameter);
        }

        return trimmed;
    }

    /// <summary>Validates and trims an optional lowercase slug.</summary>
    internal static string? Optional(string? id, string parameter, string name)
    {
        var trimmed = id?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? null
            : Validate(trimmed, parameter, name);
    }
}
