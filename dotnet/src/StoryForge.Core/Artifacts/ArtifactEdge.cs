using StoryForge.Core.Common;

namespace StoryForge.Core.Artifacts;

/// <summary>
/// One directed input relationship: <see cref="Child"/> was produced from
/// <see cref="Parent"/>. A child may have many inputs, each with one role.
/// </summary>
public sealed record ArtifactEdge
{
    private ArtifactEdge()
    {
    }

    /// <summary>Project both endpoints belong to.</summary>
    public required string ProjectId { get; init; }

    /// <summary>Artifact version that was produced.</summary>
    public required ArtifactRef Child { get; init; }

    /// <summary>Artifact version that was an input.</summary>
    public required ArtifactRef Parent { get; init; }

    /// <summary>One of the <see cref="ArtifactEdgeRole"/> values.</summary>
    public required string Role { get; init; }

    /// <summary>Creates a validated input edge.</summary>
    /// <exception cref="ArgumentException">
    /// The project or role is unusable, or the child names itself as its input.
    /// </exception>
    public static ArtifactEdge Create(
        string projectId,
        ArtifactRef child,
        ArtifactRef parent,
        string role)
    {
        var project = SlugId.Validate(projectId, nameof(projectId), "Project id");
        var childRef = ArtifactNode.RequireRef(child, nameof(child));
        var parentRef = ArtifactNode.RequireRef(parent, nameof(parent));

        if (childRef == parentRef)
        {
            throw new ArgumentException(
                "An artifact cannot be recorded as its own input.", nameof(parent));
        }

        return new ArtifactEdge
        {
            ProjectId = project,
            Child = childRef,
            Parent = parentRef,
            Role = ArtifactEdgeRole.Validate(role),
        };
    }
}
