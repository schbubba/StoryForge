using System.Globalization;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Qa;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Pairs each judged artifact with a human rating bound to the exact same
/// content hash. Legacy records may still supply the old record rating, but only
/// when their current text still hashes to the judged report.
/// </summary>
public sealed class QaCalibrationCommand
{
    private readonly QaReportStore _reports;
    private readonly QaRatingStore _ratings;
    private readonly QaTargetReader _targets;

    public QaCalibrationCommand(
        QaReportStore reports,
        QaRatingStore ratings,
        QaTargetReader targets)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(ratings);
        ArgumentNullException.ThrowIfNull(targets);
        _reports = reports;
        _ratings = ratings;
        _targets = targets;
    }

    public async Task<int> ExecuteAsync(
        DraftStore store,
        int minimumSamples,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var reports = await _reports
            .ReadAllUnderAsync(store.Directory, cancellationToken)
            .ConfigureAwait(false);
        var samples = new List<QaCalibrationSample>();
        foreach (var report in reports
            .Where(stored => stored.Report.Judgment is not null)
            .GroupBy(stored => (
                RecordId: stored.Report.Artifact.RecordId,
                stored.Report.Artifact.ArtifactId,
                stored.Report.Artifact.ContentHash,
                Provider: stored.Report.Judgment!.ProviderId,
                Model: stored.Report.Judgment.ModelId,
                Prompt: stored.Report.Judgment.PromptVersion))
            .Select(group => group
                .OrderBy(stored => stored.Report.Judgment!.JudgedAt)
                .ThenBy(stored => stored.Report.ReportId, StringComparer.Ordinal)
                .Last()
                .Report))
        {
            var target = await TryLoadCurrentAsync(store, report, cancellationToken)
                .ConfigureAwait(false);
            if (target is null
                || !string.Equals(
                    target.ContentHash,
                    report.Artifact.ContentHash,
                    StringComparison.Ordinal))
            {
                continue;
            }

            var rating = await FindRatingAsync(
                    store, target, report, cancellationToken)
                .ConfigureAwait(false);
            if (rating is null)
            {
                continue;
            }

            var judgment = report.Judgment!;
            samples.Add(new QaCalibrationSample(
                report.Artifact.ArtifactId,
                report.Artifact.ContentHash,
                judgment.Score,
                rating.Score,
                judgment.JudgedAt,
                rating.RatedAt,
                judgment.ProviderId,
                judgment.ModelId,
                judgment.PromptVersion,
                judgment.Dimensions.ToDictionary(
                    dimension => dimension.Name,
                    dimension => (double)dimension.Score,
                    StringComparer.Ordinal)));
        }

        var groups = samples
            .GroupBy(sample => (
                Provider: sample.JudgeProvider ?? "-",
                Model: sample.JudgeModel ?? "-",
                Prompt: sample.PromptVersion ?? "-"))
            .ToArray();
        if (groups.Length == 0)
        {
            await PrintAsync(
                    QaCalibrationReport.From(Array.Empty<QaCalibrationSample>(), minimumSamples),
                    output)
                .ConfigureAwait(false);
            return 0;
        }

        foreach (var group in groups)
        {
            var calibration = QaCalibrationReport.From(
                group.ToArray(),
                minimumSamples);
            await PrintAsync(calibration, output).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<QaTarget?> TryLoadCurrentAsync(
        DraftStore store,
        QaReport report,
        CancellationToken cancellationToken)
    {
        if (report.Artifact.RecordId is null)
        {
            return null;
        }

        var separator = report.Artifact.ArtifactId.LastIndexOf(':');
        var sceneId = report.Artifact.ArtifactType == ArtifactTypes.Scene
            && separator > 0
                ? report.Artifact.ArtifactId[(separator + 1)..]
                : null;
        try
        {
            return await _targets
                .LoadAsync(store, report.Artifact.RecordId, sceneId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException
                or InvalidDataException)
        {
            return null;
        }
    }

    private async Task<DraftRating?> FindRatingAsync(
        DraftStore store,
        QaTarget target,
        QaReport report,
        CancellationToken cancellationToken)
    {
        var sidecar = await _ratings
            .ReadLatestAsync(
                target.Directory,
                report.Artifact.ArtifactId,
                report.Artifact.ContentHash,
                cancellationToken)
            .ConfigureAwait(false);
        DraftRating? legacy = null;
        if (report.Artifact.RecordId is not null
            && report.Artifact.ArtifactType == ArtifactTypes.EpisodeDraft)
        {
            try
            {
                legacy = await store
                    .ReadRatingAsync(report.Artifact.RecordId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                legacy = null;
            }
        }

        return sidecar is null
            ? legacy
            : legacy is null || sidecar.Rating.RatedAt >= legacy.RatedAt
                ? new DraftRating(
                    sidecar.Rating.Score,
                    sidecar.Rating.Notes,
                    sidecar.Rating.RatedAt)
                : legacy;
    }

    private static async Task PrintAsync(
        QaCalibrationReport calibration,
        TextWriter output)
    {
        var interval = calibration.Difference95;
        await output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"samples={calibration.SampleCount} minimum={calibration.MinimumSamples} "
                + $"meets-minimum={Bool(calibration.MeetsMinimumEvidence)} "
                + $"judge={calibration.MeanJudge:0.00} human={calibration.MeanHuman:0.00} "
                + $"bias={Signed(calibration.MeanDifference)} "
                + $"mae={calibration.MeanAbsoluteDifference:0.00} "
                + $"bias-95={Interval(interval)} "
                + $"correlation={Correlation(calibration.Correlation)}"))
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "provider=" + (calibration.Provider ?? "-") + " "
                + "model=" + (calibration.Model ?? "-") + " "
                + "prompt=" + (calibration.PromptVersion ?? "-"))
            .ConfigureAwait(false);

        foreach (var dimension in calibration.Dimensions)
        {
            await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"dimension={dimension.Name} samples={dimension.SampleCount} "
                    + $"judge={dimension.MeanJudge:0.00} "
                    + $"human-overall={dimension.MeanOverallHuman:0.00} "
                    + $"bias-vs-overall-human={Signed(dimension.MeanDifferenceFromOverallHuman)} "
                    + $"mae-vs-overall-human={dimension.MeanAbsoluteDifferenceFromOverallHuman:0.00} "
                    + $"correlation={Correlation(dimension.Correlation)}"))
                .ConfigureAwait(false);
        }
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Signed(double value) =>
        value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

    private static string Correlation(double? value) =>
        value is double correlation
            ? correlation.ToString("0.00", CultureInfo.InvariantCulture)
            : "-";

    private static string Interval((double Low, double High)? interval) =>
        interval is { } value
            ? $"[{Signed(value.Low)}, {Signed(value.High)}]"
            : "-";
}
