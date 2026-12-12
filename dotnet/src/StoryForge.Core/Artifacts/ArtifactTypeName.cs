namespace StoryForge.Core.Artifacts;

/// <summary>
/// Validation shared by artifact type names. Type values are stored, so the
/// graph keeps the value opaque and leaves the known names to a domain.
/// </summary>
public static class ArtifactTypeName
{
    /// <summary>Longest accepted type name.</summary>
    public const int MaxLength = 64;

    /// <summary>Validates and trims an artifact type name.</summary>
    /// <exception cref="ArgumentException">The type is blank, too long or contains whitespace.</exception>
    public static string Validate(string? artifactType, string parameter = "artifactType")
    {
        if (string.IsNullOrWhiteSpace(artifactType))
        {
            throw new ArgumentException("Artifact type is required.", parameter);
        }

        var trimmed = artifactType.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException(
                $"Artifact type must be at most {MaxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException(
                "Artifact type must not contain whitespace.", parameter);
        }

        return trimmed;
    }
}
