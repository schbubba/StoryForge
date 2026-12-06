namespace StoryForge.Core.Common;

/// <summary>Trimming and length rules shared by the brief value types.</summary>
internal static class TextValue
{
    /// <summary>Trims a required field and rejects a blank or over-long value.</summary>
    internal static string Required(string? value, string parameter, string name, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException($"{name} is required.", parameter);
        }

        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {maxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        return trimmed;
    }

    /// <summary>Trims an optional field; blank becomes <see langword="null"/>.</summary>
    internal static string? Optional(string? value, string parameter, string name, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {maxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        return trimmed;
    }
}
