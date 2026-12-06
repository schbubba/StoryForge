namespace StoryForge.Core.Artifacts;

/// <summary>
/// Lifecycle status of one graph node. Values are persisted; an artifact is
/// never overwritten, so approval and rejection are recorded on its version.
/// </summary>
public static class ArtifactStatus
{
    /// <summary>Recorded but not yet produced.</summary>
    public const string Pending = "pending";

    /// <summary>Produced and awaiting review.</summary>
    public const string Draft = "draft";

    /// <summary>Accepted as the version to build on.</summary>
    public const string Approved = "approved";

    /// <summary>Reviewed and not accepted.</summary>
    public const string Rejected = "rejected";

    /// <summary>An approved replacement exists.</summary>
    public const string Superseded = "superseded";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        Pending,
        Draft,
        Approved,
        Rejected,
        Superseded,
    };

    /// <summary>Whether <paramref name="status"/> is one of the recorded statuses.</summary>
    public static bool IsKnown(string? status) => status is not null && Known.Contains(status);

    /// <summary>Validates and trims a status name.</summary>
    /// <exception cref="ArgumentException">The status is blank or not one of the known values.</exception>
    public static string Validate(string? status, string parameter = "status")
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            throw new ArgumentException("Artifact status is required.", parameter);
        }

        var trimmed = status.Trim();
        if (!Known.Contains(trimmed))
        {
            throw new ArgumentException(
                $"'{trimmed}' is not an artifact status; use one of: {string.Join(", ", Known)}.",
                parameter);
        }

        return trimmed;
    }
}
