using System.Globalization;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;

namespace StoryForge.App;

/// <summary>
/// Prints one row per stored draft, oldest first: project/episode scope,
/// artifact type, identity and parent lineage, length against target, lint verdict,
/// finish reason, tokens, requested budget, model, engine provenance, speed and
/// prompt version.
/// </summary>
/// <remarks>Read-only. Reports what records already say; it runs no inference.</remarks>
public sealed class CompareCommand
{
    private static readonly string[] Headers =
    {
        "id", "title", "project", "episode", "artifact", "identity", "parent", "words", "lint",
        "rating", "finish", "tokens", "budget", "model", "engine-version", "backend",
        "device", "duration", "first-token", "prompt",
    };

    private readonly DraftStore _store;

    public CompareCommand(DraftStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <returns>0 when the report was produced, including when there are no records.</returns>
    public async Task<int> ExecuteAsync(
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var summaries = await _store.ReadSummariesAsync(cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"drafts: {_store.Directory}").ConfigureAwait(false);

        if (summaries.Count == 0)
        {
            await output.WriteLineAsync("No draft records found.").ConfigureAwait(false);
            return 0;
        }

        var rows = summaries
            .Select(summary => new[]
            {
                summary.Id,
                Truncate(summary.Title, 32),
                summary.ProjectId ?? "-",
                summary.EpisodeId ?? "-",
                summary.ArtifactType ?? "-",
                ArtifactReference.Format(summary.ArtifactId, summary.ArtifactVersion),
                ArtifactReference.Format(summary.ParentArtifactId, summary.ParentArtifactVersion),
                summary.TargetWordCount is int target
                    ? $"{Number(summary.WordCount)}/{Number(target)}"
                    : Number(summary.WordCount),
                summary.LintPassed
                    ? "pass"
                    : $"fail {Number(summary.ErrorCount)}e/{Number(summary.WarningCount)}w",
                summary.Rating is int rating ? Number(rating) : "-",
                summary.FinishReason ?? "unknown",
                summary.TotalTokens is int tokens ? Number(tokens) : "-",
                summary.MaxTokens is int budget ? Number(budget) : "-",
                summary.ModelId is null
                    ? "-"
                    : $"{summary.ProviderId}/{summary.ModelId}",
                summary.ProviderVersion ?? "-",
                summary.Backend ?? "-",
                summary.Device ?? "-",
                Seconds(summary.DurationMs),
                Seconds(summary.FirstTokenMs),
                summary.PromptVersion,
            })
            // Titles, ids and engine fields come from a record that may have been
            // written beside an untrusted brief or a model reply.
            .Select(cells => cells.Select(cell => TerminalText.Sanitize(cell, singleLine: true))
                .ToArray())
            .ToArray();

        WriteTable(output, rows);

        var failures = summaries.Count(summary => !summary.LintPassed);
        await output.WriteLineAsync(
                $"records: {Number(summaries.Count)}, lint failures: {Number(failures)}")
            .ConfigureAwait(false);

        return 0;
    }

    private static void WriteTable(TextWriter output, IReadOnlyList<string[]> rows)
    {
        var widths = new int[Headers.Length];
        for (var column = 0; column < Headers.Length; column++)
        {
            widths[column] = rows.Max(row => row[column].Length);
            widths[column] = Math.Max(widths[column], Headers[column].Length);
        }

        WriteRow(output, Headers, widths);
        WriteRow(output, widths.Select(width => new string('-', width)).ToArray(), widths);

        foreach (var row in rows)
        {
            WriteRow(output, row, widths);
        }
    }

    private static void WriteRow(TextWriter output, string[] cells, int[] widths)
    {
        var line = string.Join(
            "  ",
            cells.Select((cell, index) => cell.PadRight(widths[index])));
        output.WriteLine(line.TrimEnd());
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Seconds(double? milliseconds) =>
        milliseconds is double value
            ? (value / 1000).ToString("0.0", CultureInfo.InvariantCulture) + "s"
            : "-";

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..(length - 3)] + "...";
}
