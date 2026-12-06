namespace StoryForge.Core.Episodes;

/// <summary>Drafts one episode from a validated brief.</summary>
public interface IEpisodeDraftingService
{
    /// <summary>
    /// Streams one draft, optionally pinning the provider and model.
    /// </summary>
    /// <param name="target">
    /// Provider and/or model to request; unset values are chosen by the service.
    /// </param>
    /// <remarks>
    /// Yields text deltas followed by exactly one <see cref="EpisodeDraftCompleted"/>.
    /// Failures of the inference service propagate as
    /// <see cref="InferencePlatform.Contracts.InferenceServiceException"/>; a
    /// cancelled draft throws <see cref="OperationCanceledException"/>.
    /// </remarks>
    IAsyncEnumerable<EpisodeDraftEvent> DraftAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default);
}
