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

    /// <summary>
    /// Streams one repair attempt for a draft that failed typed lint constraints.
    /// </summary>
    /// <param name="previousDraft">The failed draft the repair must replace.</param>
    /// <param name="findings">Formatted typed findings, one line each, to include in the prompt.</param>
    /// <param name="target">
    /// Provider and/or model to request; unset values are chosen by the service.
    /// </param>
    /// <remarks>
    /// This is a separate operation so the service never retries on its own; the
    /// orchestration layer decides whether a typed failure is repairable.
    /// </remarks>
    IAsyncEnumerable<EpisodeDraftEvent> RepairAsync(
        EpisodeBrief brief,
        EpisodeDraft previousDraft,
        IReadOnlyList<string> findings,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default);
}
