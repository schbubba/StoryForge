using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.App;

/// <summary>Produces and reads independent QA reports for saved artifacts.</summary>
public sealed class QaCommand
{
    private readonly QaTargetReader _targets;
    private readonly QaReportStore _reports;
    private readonly IQaJudge? _judge;
    private readonly QaRatingStore? _ratings;

    public QaCommand(
        QaTargetReader targets,
        QaReportStore reports,
        IQaJudge? judge = null,
        QaRatingStore? ratings = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(reports);
        _targets = targets;
        _reports = reports;
        _judge = judge;
        _ratings = ratings;
    }

    /// <summary>Runs deterministic QA and writes a new report.</summary>
    public async Task<int> ReportAsync(
        DraftStore store,
        string id,
        string? sceneId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var target = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var artifact = ArtifactFor(target);
        var stored = await _reports
            .WriteAsync(
                target.Directory,
                artifact,
                target.Deterministic,
                judgment: null,
                cancellationToken)
            .ConfigureAwait(false);

        await PrintAsync(stored, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs the model judge and writes a new report with its judgment.</summary>
    public async Task<int> JudgeAsync(
        DraftStore store,
        string id,
        string? sceneId,
        InferenceTarget? target,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);
        if (_judge is null)
        {
            throw new InvalidOperationException("No QA judge is configured.");
        }

        var qaTarget = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var judgment = await _judge
            .JudgeAsync(qaTarget.Brief, qaTarget.Text, target, cancellationToken)
            .ConfigureAwait(false);
        var artifact = ArtifactFor(qaTarget);
        var stored = await _reports
            .WriteAsync(
                qaTarget.Directory,
                artifact,
                qaTarget.Deterministic,
                judgment,
                cancellationToken)
            .ConfigureAwait(false);

        await PrintAsync(stored, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Records a hash-bound human rating for one artifact.</summary>
    public async Task<int> RateAsync(
        DraftStore store,
        string id,
        string? sceneId,
        int score,
        string? notes,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);
        if (_ratings is null)
        {
            throw new InvalidOperationException("No QA rating store is configured.");
        }

        var target = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var stored = await _ratings
            .WriteAsync(
                target.Directory,
                target.ArtifactId,
                target.ContentHash,
                score,
                notes,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync(
                $"rating={stored.Path} artifact={stored.Rating.ArtifactId} "
                + $"hash={stored.Rating.ContentHash} score={stored.Rating.Score}")
            .ConfigureAwait(false);
        if (stored.Rating.Notes is string ratingNotes)
        {
            await output.WriteLineAsync($"notes={ratingNotes}").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Lists the durable reports for one artifact, oldest first.</summary>
    public async Task<int> ListAsync(
        DraftStore store,
        string id,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var target = await _targets
            .LoadAsync(store, id, sceneId: null, cancellationToken)
            .ConfigureAwait(false);
        var reports = await _reports
            .ReadAllAsync(target.Directory, target.ArtifactId, cancellationToken)
            .ConfigureAwait(false);

        if (reports.Count == 0)
        {
            await output.WriteLineAsync(
                    $"artifact={target.ArtifactId} reports=0")
                .ConfigureAwait(false);
            return 0;
        }

        foreach (var stored in reports)
        {
            var summary = QaReportSummary.From(stored.Report);
            await output.WriteLineAsync(
                    $"report={summary.ReportId} artifact={summary.ArtifactId} "
                    + $"hash={summary.ContentHash} created={summary.CreatedAt:O} "
                    + $"passed={summary.DeterministicPassed.ToString().ToLowerInvariant()} "
                    + $"errors={summary.ErrorCount} warnings={summary.WarningCount} "
                    + $"judge={Judge(summary.JudgeScore)}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    private static QaArtifact ArtifactFor(QaTarget target) => QaArtifact.Create(
        target.ArtifactId,
        target.ArtifactType,
        target.ContentHash,
        target.Version,
        target.RecordId);

    private static async Task PrintAsync(StoredQaReport stored, TextWriter output)
    {
        var report = stored.Report;
        var deterministic = report.Deterministic;
        await output.WriteLineAsync(
                $"report={stored.Path}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"artifact={report.Artifact.ArtifactId} "
                + $"type={report.Artifact.ArtifactType} "
                + "version=" + (report.Artifact.Version ?? "content-hash"))
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"hash={report.Artifact.ContentHash} words={deterministic.WordCount} "
                + "target=" + (deterministic.TargetWordCount?.ToString() ?? "none") + " "
                + $"passed={deterministic.Passed.ToString().ToLowerInvariant()} "
                + $"errors={deterministic.ErrorCount} warnings={deterministic.WarningCount}")
            .ConfigureAwait(false);

        foreach (var finding in deterministic.Findings)
        {
            var scene = finding.SceneId is null ? string.Empty : $" scene={finding.SceneId}";
            await output.WriteLineAsync(
                    $"finding={finding.Severity.ToString().ToLowerInvariant()} "
                    + $"{finding.Code}{scene}: {finding.Message}")
                .ConfigureAwait(false);
        }

        if (report.Judgment is not QaJudgment judgment)
        {
            return;
        }

        await output.WriteLineAsync(
                $"judge={judgment.Score:0.00} model={judgment.ProviderId}/{judgment.ModelId} "
                + $"prompt={judgment.PromptVersion} request={judgment.RequestId}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"judge-summary: {judgment.Summary}")
            .ConfigureAwait(false);
        foreach (var dimension in judgment.Dimensions)
        {
            await output.WriteLineAsync(
                    $"dimension={dimension.Name} score={dimension.Score} "
                    + $"evidence={dimension.Evidence}")
                .ConfigureAwait(false);
        }
    }

    private static string Judge(double? score) =>
        score is double value ? value.ToString("0.00") : "-";
}
