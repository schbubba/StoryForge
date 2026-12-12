using System.Globalization;
using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Qa;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Compares two versions of one artifact from the project graph. Prose is
/// diffed line by line; an outline or scene plan uses its JSON sidecar for a
/// field-level diff. Word counts and the latest matching QA reports are shown
/// beside the content changes. No model is called.
/// </summary>
public sealed class ArtifactDiffCommand
{
    private readonly SqliteProjectStore _projects;
    private readonly ProjectArtifactContentReader _contents;

    public ArtifactDiffCommand(SqliteProjectStore projects, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(clock);
        _projects = projects;
        _contents = new ProjectArtifactContentReader(new RevisionStore(), clock);
    }

    /// <returns>0 when the diff was produced.</returns>
    public async Task<int> ExecuteAsync(
        string projectId,
        string artifactId,
        int fromVersion,
        int toVersion,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);

        var stored = await _projects
            .LoadArtifactGraphAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var graph = stored.Graph;
        var from = new ArtifactRef(artifactId, fromVersion);
        var to = new ArtifactRef(artifactId, toVersion);
        var fromNode = graph.GetNode(from);
        var toNode = graph.GetNode(to);
        if (!string.Equals(
            fromNode.ArtifactType, toNode.ArtifactType, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Artifact versions '{from}' and '{to}' have different types.");
        }

        if (ArtifactTypes.IsMedia(fromNode.ArtifactType)
            || string.Equals(
                fromNode.ArtifactType, ArtifactTypes.Media, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Artifact '{artifactId}' is media and cannot be diffed.");
        }

        var fromContent = await _contents
            .ReadAsync(stored.Details.Directory, fromNode, cancellationToken)
            .ConfigureAwait(false);
        var toContent = await _contents
            .ReadAsync(stored.Details.Directory, toNode, cancellationToken)
            .ConfigureAwait(false);
        var fromQa = await _contents
            .ReadQaAsync(stored.Details.Directory, fromNode, cancellationToken)
            .ConfigureAwait(false);
        var toQa = await _contents
            .ReadQaAsync(stored.Details.Directory, toNode, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {stored.Details.Project.Id}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"artifact: {artifactId}").ConfigureAwait(false);
        await output.WriteLineAsync($"from: {from}").ConfigureAwait(false);
        await output.WriteLineAsync($"to: {to}").ConfigureAwait(false);
        await output.WriteLineAsync($"type: {fromNode.ArtifactType}").ConfigureAwait(false);
        await WriteDeltasAsync(fromContent, toContent, fromQa, toQa, output)
            .ConfigureAwait(false);

        if (fromContent.Structured is JsonElement fromJson
            && toContent.Structured is JsonElement toJson)
        {
            var diff = ArtifactDiff.Structure(fromJson, toJson);
            await output.WriteLineAsync("format: structured").ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"fields: +{Number(diff.Added)} -{Number(diff.Removed)} "
                    + $"~{Number(diff.Changed)} ={Number(diff.Unchanged)}")
                .ConfigureAwait(false);
            if (!diff.HasChanges)
            {
                await output.WriteLineAsync("No field changes.").ConfigureAwait(false);
                return 0;
            }

            foreach (var change in diff.Changes)
            {
                var line = change.Kind switch
                {
                    FieldChangeKind.Added => $"add: {change.Path} = {change.NewValue}",
                    FieldChangeKind.Removed => $"remove: {change.Path} = {change.OldValue}",
                    _ => $"change: {change.Path}: {change.OldValue} -> {change.NewValue}",
                };
                await output.WriteLineAsync(line).ConfigureAwait(false);
            }

            return 0;
        }

        var textDiff = ArtifactDiff.Text(fromContent.Text, toContent.Text);
        await output.WriteLineAsync("format: text").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"lines: +{Number(textDiff.Added)} -{Number(textDiff.Removed)}")
            .ConfigureAwait(false);
        if (!textDiff.HasChanges)
        {
            await output.WriteLineAsync("No content changes.").ConfigureAwait(false);
            return 0;
        }

        if (!fromContent.Text.Contains('\n') && !toContent.Text.Contains('\n'))
        {
            await output.WriteLineAsync(
                    "change: " + ArtifactDiff.Inline(fromContent.Text, toContent.Text))
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync($"--- {from}").ConfigureAwait(false);
        await output.WriteLineAsync($"+++ {to}").ConfigureAwait(false);
        foreach (var line in textDiff.Lines)
        {
            var prefix = line.Kind switch
            {
                DiffLineKind.Added => "+ ",
                DiffLineKind.Removed => "- ",
                _ => "  ",
            };
            await output.WriteLineAsync(prefix + line.Text).ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task WriteDeltasAsync(
        ProjectArtifactContent from,
        ProjectArtifactContent to,
        StoredQaReport? fromQa,
        StoredQaReport? toQa,
        TextWriter output)
    {
        if (string.Equals(
            from.Node.ArtifactType, ArtifactTypes.Brief, StringComparison.Ordinal))
        {
            return;
        }

        var fromWords = CountWords(from.Text);
        var toWords = CountWords(to.Text);
        await output.WriteLineAsync(
                $"length: words={Number(fromWords)}->{Number(toWords)} "
                + $"(words {Signed(toWords - fromWords)})")
            .ConfigureAwait(false);

        var fromTarget = fromQa?.Report.Deterministic.TargetWordCount;
        var toTarget = toQa?.Report.Deterministic.TargetWordCount;
        if (fromTarget is not null || toTarget is not null)
        {
            var delta = fromTarget is int oldTarget && toTarget is int newTarget
                ? $" (words {Signed(newTarget - oldTarget)})"
                : string.Empty;
            await output.WriteLineAsync(
                    $"target: {FormatTarget(fromTarget)}->{FormatTarget(toTarget)}{delta}")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                $"qa: {FormatQa(fromQa)} -> {FormatQa(toQa)}")
            .ConfigureAwait(false);
    }

    private static string FormatQa(StoredQaReport? stored)
    {
        if (stored is null)
        {
            return "none";
        }

        var report = stored.Report.Deterministic;
        var score = stored.Report.Judgment is { } judgment
            ? $" score={judgment.Score.ToString("0.0#", CultureInfo.InvariantCulture)}"
            : string.Empty;
        return $"{(report.Passed ? "pass" : "fail")} "
            + $"{Number(report.ErrorCount)}e/{Number(report.WarningCount)}w{score}";
    }

    private static string FormatTarget(int? target) =>
        target is int value ? Number(value) : "-";

    private static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Number(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string Signed(int value) => value switch
    {
        > 0 => "+" + Number(value),
        < 0 => Number(value),
        _ => "0",
    };
}
