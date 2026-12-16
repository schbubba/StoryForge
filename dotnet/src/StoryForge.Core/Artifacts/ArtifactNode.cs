using StoryForge.Core.Common;

namespace StoryForge.Core.Artifacts;

/// <summary>
/// One immutable artifact version in a project's lineage graph. The node keeps
/// its own identity, scope, review status and the record that holds its content;
/// it never carries the content itself.
/// </summary>
public sealed record ArtifactNode
{
    private ArtifactNode()
    {
    }

    /// <summary>Project the artifact belongs to.</summary>
    public required string ProjectId { get; init; }

    /// <summary>Artifact family and version this node holds.</summary>
    public required ArtifactRef Ref { get; init; }

    /// <summary>An artifact type name, validated by <see cref="ArtifactTypeName"/>.</summary>
    public required string ArtifactType { get; init; }

    /// <summary>One of the <see cref="ArtifactStatus"/> values.</summary>
    public required string Status { get; init; }

    /// <summary>SHA-256 of the canonical artifact content, lowercase hex, when known.</summary>
    public string? ContentHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Creates a validated graph node.</summary>
    /// <exception cref="ArgumentException">
    /// The project, artifact type, status or hash is unusable.
    /// </exception>
    public static ArtifactNode Create(
        string projectId,
        ArtifactRef artifactRef,
        string artifactType,
        string status,
        DateTimeOffset createdAt,
        string? contentHash = null)
    {
        var project = SlugId.Validate(projectId, nameof(projectId), "Project id");
        var reference = RequireRef(artifactRef, nameof(artifactRef));

        return new ArtifactNode
        {
            ProjectId = project,
            Ref = reference,
            ArtifactType = ArtifactTypeName.Validate(artifactType),
            Status = ArtifactStatus.Validate(status),
            ContentHash = ValidateContentHash(contentHash),
            CreatedAt = createdAt,
        };
    }

    /// <summary>Validates a reference that may have come from a default value.</summary>
    public static ArtifactRef RequireRef(ArtifactRef artifactRef, string parameter)
    {
        if (artifactRef.ArtifactId is null)
        {
            throw new ArgumentException("Artifact reference is required.", parameter);
        }

        return new ArtifactRef(artifactRef.ArtifactId, artifactRef.Version);
    }

    private static string? ValidateContentHash(string? contentHash)
    {
        if (string.IsNullOrWhiteSpace(contentHash))
        {
            return null;
        }

        var trimmed = contentHash.Trim();
        if (trimmed.Length != 64 || !trimmed.All(character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new ArgumentException(
                "Content hash must be a lowercase SHA-256 hex digest.", nameof(contentHash));
        }

        return trimmed;
    }
}
