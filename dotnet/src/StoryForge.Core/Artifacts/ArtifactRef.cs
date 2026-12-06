namespace StoryForge.Core.Artifacts;

/// <summary>
/// One immutable version of one artifact. A reference is the graph key: the
/// artifact id names the family, and the version selects one node in it.
/// </summary>
public readonly record struct ArtifactRef
{
    /// <summary>Creates a reference to one version of an artifact.</summary>
    /// <exception cref="ArgumentException"><paramref name="artifactId"/> is blank or has invalid characters.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than one.</exception>
    public ArtifactRef(string artifactId, int version)
    {
        ArtifactId = ArtifactIds.Validate(artifactId, nameof(artifactId));

        if (version < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(version), version, "Artifact version must be one or greater.");
        }

        Version = version;
    }

    /// <summary>Identifier shared by every version of the artifact.</summary>
    public string ArtifactId { get; }

    /// <summary>One-based version number within the artifact family.</summary>
    public int Version { get; }

    /// <summary>Display form, <c>artifactId@version</c>.</summary>
    public override string ToString() => $"{ArtifactId}@{Version}";
}
