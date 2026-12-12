using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.ShortDrama.Exports;

/// <summary>Chooses the exact artifact versions an export may publish.</summary>
public static class ExportSelection
{
    /// <summary>
    /// The newest approved episode-draft version for one episode.
    /// Unapproved, rejected and superseded versions are never exported.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The episode has no approved episode draft.
    /// </exception>
    public static ArtifactNode RequireApprovedEpisodeDraft(
        ArtifactGraph graph,
        string episodeId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentException.ThrowIfNullOrWhiteSpace(episodeId);

        var approved = graph.Nodes
            .Where(node => string.Equals(
                node.ArtifactType, ArtifactTypes.EpisodeDraft, StringComparison.Ordinal))
            .Where(node => string.Equals(node.EpisodeId, episodeId, StringComparison.Ordinal))
            .Where(node => string.Equals(
                node.Status, ArtifactStatus.Approved, StringComparison.Ordinal))
            .OrderByDescending(node => node.Ref.Version)
            .FirstOrDefault();

        return approved ?? throw new InvalidDataException(
            $"Episode '{episodeId}' has no approved episode draft. "
            + "Approve an episode-draft version before exporting it.");
    }
}
