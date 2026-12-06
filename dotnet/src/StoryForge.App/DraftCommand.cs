using System.Globalization;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>
/// Runs the drafting use case for one brief file: streamed text to the caller's
/// output, then a durable record, lint findings and provenance to diagnostics.
/// </summary>
public sealed class DraftCommand
{
    private readonly IEpisodeDraftingService _drafting;
    private readonly DraftLinter _linter;
    private readonly DraftStore _store;

    public DraftCommand(IEpisodeDraftingService drafting, DraftLinter linter, DraftStore store)
    {
        ArgumentNullException.ThrowIfNull(drafting);
        ArgumentNullException.ThrowIfNull(linter);
        ArgumentNullException.ThrowIfNull(store);

        _drafting = drafting;
        _linter = linter;
        _store = store;
    }

    /// <returns>
    /// 0 when a complete draft was written; 1 when the stream ended without one.
    /// </returns>
    public Task<int> ExecuteAsync(
        string briefPath,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            briefPath, new InferenceTarget(), output, error, cancellationToken);

    /// <summary>Streams one draft using an optional provider/model selection.</summary>
    public async Task<int> ExecuteAsync(
        string briefPath,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var brief = await BriefFile.ReadAsync(briefPath, cancellationToken).ConfigureAwait(false);

        EpisodeDraft? draft = null;
        await foreach (var draftEvent in _drafting
            .DraftAsync(brief, target, cancellationToken)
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

        var lint = _linter.Lint(brief, draft);
        var stored = await _store
            .SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version, cancellationToken)
            .ConfigureAwait(false);

        await error.WriteLineAsync($"record={stored.Directory}").ConfigureAwait(false);
        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"lint: {(lint.Passed ? "passed" : "failed")} words={lint.WordCount} "
                + $"target={lint.TargetWordCount?.ToString(CultureInfo.InvariantCulture) ?? "none"} "
                + $"findings={lint.Findings.Count}"))
            .ConfigureAwait(false);

        foreach (var finding in lint.Findings)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"lint: {finding.Severity.ToString().ToLowerInvariant()} {finding.Code}: {finding.Message}"))
                .ConfigureAwait(false);
        }

        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"request={draft.RequestId} provider={draft.ProviderId} model={draft.ModelId} "
                + $"finish={draft.FinishReason} tokens={draft.Usage?.TotalTokens ?? 0}"))
            .ConfigureAwait(false);

        return 0;
    }
}
