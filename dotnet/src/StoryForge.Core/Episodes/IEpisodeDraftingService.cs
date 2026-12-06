namespace StoryForge.Core.Episodes;

/// <summary>Drafts one episode from a validated brief.</summary>
public interface IEpisodeDraftingService
{
    /// <summary>
    /// Streams one draft.
    /// </summary>
    /// <remarks>
    /// Yields text deltas followed by exactly one <see cref="EpisodeDraftCompleted"/>.
    /// Failures of the inference service propagate as
    /// <see cref="InferencePlatform.Contracts.InferenceServiceException"/>; a
    /// cancelled draft throws <see cref="OperationCanceledException"/>.
    /// </remarks>
    IAsyncEnumerable<EpisodeDraftEvent> DraftAsync(
        EpisodeBrief brief,
        CancellationToken cancellationToken = default);
}
