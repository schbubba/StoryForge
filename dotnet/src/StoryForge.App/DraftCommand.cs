using System.Globalization;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>
/// Runs the drafting use case for one brief file: streamed text to the caller's
/// output, provenance to diagnostics.
/// </summary>
public sealed class DraftCommand
{
    private readonly IEpisodeDraftingService _drafting;

    public DraftCommand(IEpisodeDraftingService drafting)
    {
        ArgumentNullException.ThrowIfNull(drafting);
        _drafting = drafting;
    }

    /// <returns>
    /// 0 when a complete draft was written; 1 when the stream ended without one.
    /// </returns>
    public async Task<int> ExecuteAsync(
        string briefPath,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var brief = await BriefFile.ReadAsync(briefPath, cancellationToken).ConfigureAwait(false);

        EpisodeDraft? draft = null;
        await foreach (var draftEvent in _drafting
            .DraftAsync(brief, cancellationToken)
            .ConfigureAwait(false))
        {
            switch (draftEvent)
            {
                case EpisodeDraftDelta delta:
                    await output.WriteAsync(delta.Text).ConfigureAwait(false);
                    break;

                case EpisodeDraftCompleted completed:
                    draft = completed.Draft;
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unhandled draft event {draftEvent.GetType().Name}.");
            }
        }

        await output.WriteLineAsync().ConfigureAwait(false);

        if (draft is null)
        {
            await error.WriteLineAsync("The draft stream ended without a completed draft.")
                .ConfigureAwait(false);
            return 1;
        }

        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"request={draft.RequestId} provider={draft.ProviderId} model={draft.ModelId} "
                + $"finish={draft.FinishReason} tokens={draft.Usage?.TotalTokens ?? 0}"))
            .ConfigureAwait(false);

        return 0;
    }
}
