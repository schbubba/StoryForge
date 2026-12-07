using StoryForge.Core.Context;

namespace StoryForge.Core.Episodes;

/// <summary>Generates the outline and scene drafts that seed one episode draft.</summary>
public interface IEpisodePlanningService
{
    /// <summary>
    /// Generates an outline and complete scene drafts for one brief, optionally
    /// pinning the provider and model.
    /// </summary>
    /// <remarks>
    /// The returned artifacts are the drafting inputs and are persisted unchanged
    /// when the run has a project scope. Service failures propagate unchanged; a
    /// malformed or truncated plan is reported as <see cref="InvalidDataException"/>.
    /// </remarks>
    Task<EpisodeArtifacts> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default);
}
