namespace StoryForge.ShortDrama.Qa;

/// <summary>One judge-versus-human comparison for the same artifact version.</summary>
public sealed record QaCalibrationSample(
    string ArtifactId,
    string ContentHash,
    double JudgeScore,
    int HumanScore,
    DateTimeOffset JudgedAt,
    DateTimeOffset RatedAt,
    string? JudgeProvider = null,
    string? JudgeModel = null,
    string? PromptVersion = null,
    IReadOnlyDictionary<string, double>? DimensionScores = null);

/// <summary>
/// One rubric dimension's judge score compared with the artifact's overall human
/// rating. Only one overall human score is recorded, so every dimension row
/// shares that baseline: <see cref="MeanDifferenceFromOverallHuman"/> and
/// <see cref="MeanAbsoluteDifferenceFromOverallHuman"/> are not per-dimension
/// human measurements, and the CLI prints them as overall-score comparisons.
/// </summary>
public sealed record QaCalibrationDimension(
    string Name,
    int SampleCount,
    double MeanJudge,
    double MeanOverallHuman,
    double MeanDifferenceFromOverallHuman,
    double MeanAbsoluteDifferenceFromOverallHuman,
    double? Correlation)
{
    /// <summary>True when the judge scores this dimension above the overall human rating.</summary>
    public bool IsOptimistic => MeanDifferenceFromOverallHuman > 0;
}

/// <summary>
/// Calibration evidence for one judge configuration. Small samples are
/// reported, not treated as proof; routing or approval must check
/// <see cref="MeetsMinimumEvidence"/> before relying on a judge score.
/// </summary>
public sealed record QaCalibrationReport
{
    public const int DefaultMinimumSamples = 10;

    public required int SampleCount { get; init; }

    public required int MinimumSamples { get; init; }

    public required double MeanJudge { get; init; }

    public required double MeanHuman { get; init; }

    public required double MeanDifference { get; init; }

    public required double MeanAbsoluteDifference { get; init; }

    /// <summary>Standard error of the mean judge-human difference, when n is at least 2.</summary>
    public required double? DifferenceStandardError { get; init; }

    public required double? Correlation { get; init; }

    public required IReadOnlyList<QaCalibrationDimension> Dimensions { get; init; }

    public string? Provider { get; init; }

    public string? Model { get; init; }

    public string? PromptVersion { get; init; }

    /// <summary>The 95% interval for the mean judge-human difference, when n is at least 2.</summary>
    public (double Low, double High)? Difference95 => DifferenceStandardError is double error
        ? (MeanDifference - (1.96 * error), MeanDifference + (1.96 * error))
        : null;

    public bool MeetsMinimumEvidence => SampleCount >= MinimumSamples;

    /// <summary>Judge scores may only affect routing once the evidence threshold is met.</summary>
    public bool CanInfluenceRouting => MeetsMinimumEvidence;

    /// <summary>Judge scores may only affect approval once the evidence threshold is met.</summary>
    public bool CanInfluenceApproval => MeetsMinimumEvidence;

    /// <summary>True when the judge is at least as lenient as the human on average.</summary>
    public bool IsOptimistic => MeanDifference > 0;

    public static QaCalibrationReport From(
        IReadOnlyList<QaCalibrationSample> samples,
        int minimumSamples = DefaultMinimumSamples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (minimumSamples < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumSamples));
        }

        var models = samples
            .Select(sample => sample.JudgeModel)
            .Where(model => model is not null)
            .Select(model => model!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var providers = samples
            .Select(sample => sample.JudgeProvider)
            .Where(provider => provider is not null)
            .Select(provider => provider!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var prompts = samples
            .Select(sample => sample.PromptVersion)
            .Where(version => version is not null)
            .Select(version => version!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (models.Length > 1 || providers.Length > 1 || prompts.Length > 1)
        {
            throw new ArgumentException(
                "Calibration samples must use one provider, judge model and prompt version.",
                nameof(samples));
        }

        if (samples.Count == 0)
        {
            return new QaCalibrationReport
            {
                SampleCount = 0,
                MinimumSamples = minimumSamples,
                MeanJudge = 0,
                MeanHuman = 0,
                MeanDifference = 0,
                MeanAbsoluteDifference = 0,
                DifferenceStandardError = null,
                Correlation = null,
                Dimensions = Array.Empty<QaCalibrationDimension>(),
            };
        }
        var judge = samples.Select(sample => sample.JudgeScore).ToArray();
        var human = samples.Select(sample => (double)sample.HumanScore).ToArray();
        var differences = judge.Zip(human, (left, right) => left - right).ToArray();

        return new QaCalibrationReport
        {
            SampleCount = samples.Count,
            MinimumSamples = minimumSamples,
            MeanJudge = judge.Average(),
            MeanHuman = human.Average(),
            MeanDifference = differences.Average(),
            MeanAbsoluteDifference = differences.Average(Math.Abs),
            DifferenceStandardError = StandardError(differences),
            Correlation = Pearson(judge, human),
            Dimensions = BuildDimensions(samples),
            Provider = providers.SingleOrDefault(),
            Model = models.SingleOrDefault(),
            PromptVersion = prompts.SingleOrDefault(),
        };
    }

    /// <summary>Pearson correlation, or null when either series has no variance.</summary>
    public static double? Pearson(
        IReadOnlyList<double> left,
        IReadOnlyList<double> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Count != right.Count || left.Count < 2)
        {
            return null;
        }

        var leftMean = left.Average();
        var rightMean = right.Average();
        var numerator = 0d;
        var leftSquares = 0d;
        var rightSquares = 0d;
        for (var index = 0; index < left.Count; index++)
        {
            var leftDelta = left[index] - leftMean;
            var rightDelta = right[index] - rightMean;
            numerator += leftDelta * rightDelta;
            leftSquares += leftDelta * leftDelta;
            rightSquares += rightDelta * rightDelta;
        }

        var denominator = Math.Sqrt(leftSquares * rightSquares);
        return denominator == 0 ? null : numerator / denominator;
    }

    private static IReadOnlyList<QaCalibrationDimension> BuildDimensions(
        IReadOnlyList<QaCalibrationSample> samples)
    {
        var names = samples
            .SelectMany(sample => sample.DimensionScores?.Keys ?? Array.Empty<string>())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        var dimensions = new List<QaCalibrationDimension>();
        foreach (var name in names)
        {
            var values = samples
                .Where(sample => sample.DimensionScores?.TryGetValue(name, out _) == true)
                .Select(sample => (
                    Judge: sample.DimensionScores![name],
                    OverallHuman: (double)sample.HumanScore))
                .ToArray();
            if (values.Length == 0)
            {
                continue;
            }

            var judge = values.Select(value => value.Judge).ToArray();
            var overallHuman = values.Select(value => value.OverallHuman).ToArray();
            var differences = judge
                .Zip(overallHuman, (left, right) => left - right)
                .ToArray();
            dimensions.Add(new QaCalibrationDimension(
                name,
                values.Length,
                judge.Average(),
                overallHuman.Average(),
                differences.Average(),
                differences.Average(Math.Abs),
                Pearson(judge, overallHuman)));
        }

        return dimensions;
    }

    private static double? StandardError(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
        {
            return null;
        }

        var mean = values.Average();
        var variance = values.Sum(value => (value - mean) * (value - mean))
            / (values.Count - 1);
        return Math.Sqrt(variance) / Math.Sqrt(values.Count);
    }
}
