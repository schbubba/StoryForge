using System.Globalization;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;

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
        await output.WriteLineAsync(
                $"scope: project={summary.ProjectId ?? "-"} episode={summary.EpisodeId ?? "-"} "
                + $"artifact={summary.ArtifactType ?? "-"} parent={Parent(summary)}")
            .ConfigureAwait(false);

        if (stored.Rating.Notes is not null)
        {
            await output.WriteLineAsync($"notes: {stored.Rating.Notes}").ConfigureAwait(false);
        }

        return 0;
    }

    private static string Parent(DraftRecordSummary summary) =>
        summary.ParentArtifactId is null
            ? "-"
            : summary.ParentArtifactVersion is int version
                ? $"{summary.ParentArtifactId}@v{version.ToString(CultureInfo.InvariantCulture)}"
                : summary.ParentArtifactId;
}
