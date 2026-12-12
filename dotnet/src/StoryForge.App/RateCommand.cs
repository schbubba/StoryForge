using System.Globalization;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;

namespace StoryForge.App;

/// <summary>
/// Records a writer's score and notes against one stored draft, so calibration
/// data accumulates before any model judge exists.
/// </summary>
public sealed class RateCommand
{
    private readonly DraftStore _store;

    public RateCommand(DraftStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <returns>0 when the rating was written; failures surface as exceptions.</returns>
    public async Task<int> ExecuteAsync(
        string recordId,
        int score,
        string? notes,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        // Read first so a malformed record fails before its rating is written.
        var summary = await _store
            .ReadSummaryAsync(recordId, cancellationToken)
            .ConfigureAwait(false);
        var stored = await _store
            .RateAsync(recordId, score, notes, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync(
                $"rated {stored.Rating.Score.ToString(CultureInfo.InvariantCulture)}: {stored.RecordPath}")
            .ConfigureAwait(false);
        var scope = $"scope: project={summary.ProjectId ?? "-"} "
            + $"episode={summary.EpisodeId ?? "-"} "
            + $"artifact={summary.ArtifactType ?? "-"} "
            + $"identity={ArtifactReference.Format(summary.ArtifactId, summary.ArtifactVersion)} "
            + $"parent={ArtifactReference.Format(summary.ParentArtifactId, summary.ParentArtifactVersion)}";
        await output.WriteLineAsync(TerminalText.Sanitize(scope, singleLine: true))
            .ConfigureAwait(false);

        if (stored.Rating.Notes is not null)
        {
            // The notes are the author's own text but travel through a record that
            // a shared drafts directory makes untrusted.
            await output.WriteLineAsync(
                    $"notes: {TerminalText.Sanitize(stored.Rating.Notes)}")
                .ConfigureAwait(false);
        }

        return 0;
    }
}
