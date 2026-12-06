namespace StoryForge.Core.Artifacts;

/// <summary>
/// Why one artifact version was an input to another. A primary input is the
/// thing that was transformed; a context input informed the work without being
/// its subject, such as a project brief attached to a scene draft.
/// </summary>
public static class ArtifactEdgeRole
{
    /// <summary>The input that was transformed into the child.</summary>
    public const string Primary = "primary";

    /// <summary>Reference material that informed the child.</summary>
    public const string Context = "context";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        Primary,
        Context,
    };

    /// <summary>Whether <paramref name="role"/> is one of the recorded roles.</summary>
    public static bool IsKnown(string? role) => role is not null && Known.Contains(role);

    /// <summary>Validates and trims an edge role.</summary>
    /// <exception cref="ArgumentException">The role is blank or not one of the known values.</exception>
    public static string Validate(string? role, string parameter = "role")
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            throw new ArgumentException("Artifact edge role is required.", parameter);
        }

        var trimmed = role.Trim();
        if (!Known.Contains(trimmed))
        {
            throw new ArgumentException(
                $"'{trimmed}' is not an artifact edge role; use one of: {string.Join(", ", Known)}.",
                parameter);
        }

        return trimmed;
    }
}
