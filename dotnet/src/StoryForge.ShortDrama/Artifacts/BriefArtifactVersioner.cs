using StoryForge.Core.Artifacts;

using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Artifacts;

/// <summary>
/// Decides whether a brief needs a new graph version. A brief is content
/// addressed: an unchanged brief reuses the family head, while a changed brief
/// appends the next version and points at the version it replaces.
/// </summary>
public static class BriefArtifactVersioner
{
    /// <summary>Plans the graph version for one brief in one family.</summary>
    /// <exception cref="ArgumentException">
    /// The family id is not a brief family, or its head holds another artifact type.
    /// </exception>
    public static BriefArtifactDecision Plan(
        ArtifactGraph graph,
        string familyId,
        EpisodeBrief brief)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(brief);

        var family = ArtifactId(familyId);
        if (!BriefArtifactFamily.IsBriefFamily(family))
        {
            throw new ArgumentException(
                $"'{family}' is not a brief family.", nameof(familyId));
        }

        var hash = BriefCanonicalizer.ComputeHash(brief);
        var head = graph.Head(family);
        if (head is null)
        {
            return new BriefArtifactDecision
            {
                FamilyId = family,
                Ref = new ArtifactRef(family, 1),
                ContentHash = hash,
                Reused = false,
            };
        }

        if (!string.Equals(head.ArtifactType, ArtifactTypes.Brief, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Head '{head.Ref}' is a {head.ArtifactType}, not a brief.", nameof(familyId));
        }

        if (string.Equals(head.ContentHash, hash, StringComparison.Ordinal))
        {
            return new BriefArtifactDecision
            {
                FamilyId = family,
                Ref = head.Ref,
                ContentHash = hash,
                Reused = true,
            };
        }

        return new BriefArtifactDecision
        {
            FamilyId = family,
            Ref = new ArtifactRef(family, head.Ref.Version + 1),
            ContentHash = hash,
            Reused = false,
            PreviousRef = head.Ref,
        };
    }

    /// <summary>Builds the node for a decision that is not reusing an existing version.</summary>
    /// <exception cref="ArgumentException">
    /// The decision reuses a version, or a node field is unusable.
    /// </exception>
    public static ArtifactNode CreateNode(
        string projectId,
        BriefArtifactDecision decision,
        DateTimeOffset createdAt,
        string status = ArtifactStatus.Draft,
        string? episodeId = null,
        string? recordId = null)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (decision.Reused)
        {
            throw new ArgumentException(
                $"'{decision.Ref}' already exists; a reused brief has no new node.",
                nameof(decision));
        }

        return ArtifactNode.Create(
            projectId,
            decision.Ref,
            ArtifactTypes.Brief,
            status,
            createdAt,
            episodeId,
            recordId,
            decision.ContentHash);
    }

    private static string ArtifactId(string familyId) =>
        ArtifactIds.Validate(familyId, nameof(familyId));
}
