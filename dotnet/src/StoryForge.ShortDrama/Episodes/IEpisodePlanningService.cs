using StoryForge.ShortDrama.Context;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>Generates the outline and scene beats that seed one episode draft.</summary>
public interface IEpisodePlanningService
{
    /// <summary>
    /// Generates an outline and ordered scene beats for one brief, optionally
    /// pinning the provider and model.
    /// </summary>
    /// <remarks>
    /// The returned artifacts are the drafting inputs and are persisted unchanged.
    /// The stage result also carries the prompt version, prompt hash and request
    /// provenance. Service failures propagate unchanged; a plan cut off by the
    /// output limit gets one compact retry, and a malformed or still-truncated plan
    /// is reported as <see cref="InvalidDataException"/>.
    /// </remarks>
    Task<EpisodePlanStageResult> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default);
}
