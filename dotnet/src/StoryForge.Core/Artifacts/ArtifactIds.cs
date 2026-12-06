namespace StoryForge.Core.Artifacts;

/// <summary>Validation shared by artifact identifiers and brief family ids.</summary>
internal static class ArtifactIds
{
    internal const int MaxLength = 200;

    /// <summary>Validates and trims an artifact id or family id.</summary>
    /// <remarks>
    /// Ids are graph keys, not file paths, and may contain the <c>:</c> family
    /// separator and the mixed case of an imported record id. They may not
    /// contain whitespace, control characters, path separators or the <c>@</c>
    /// used by <see cref="ArtifactRef.ToString"/>.
    /// </remarks>
    internal static string Validate(string? id, string parameter)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Artifact id is required.", parameter);
        }

        var trimmed = id.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException(
                $"Artifact id must be at most {MaxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        foreach (var character in trimmed)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character)
                || character is '/' or '\\' or '@')
            {
                throw new ArgumentException(
                    "Artifact id must not contain whitespace, control characters, "
                    + "path separators or '@'.",
                    parameter);
            }
        }

        return trimmed;
    }
}
