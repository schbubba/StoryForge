using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.ShortDrama.Qa;

/// <summary>How serious a QA finding is.</summary>
public enum QaSeverity
{
    Info = 0,
    Warning,
    Error,
}

/// <summary>One finding in a QA report, optionally tied to a scene.</summary>
public sealed record QaFinding(
    string Code,
    QaSeverity Severity,
    string Message,
    string? SceneId = null,
    string? Evidence = null);

/// <summary>The artifact a QA report evaluated.</summary>
public sealed record QaArtifact
{
    public const int MaxIdLength = 256;

    /// <summary>Stable local artifact identity, for example <c>draft:scene-01</c>.</summary>
    public required string ArtifactId { get; init; }

    /// <summary>Artifact kind from <see cref="ArtifactTypes"/> or <c>draft</c>.</summary>
    public required string ArtifactType { get; init; }

    /// <summary>
    /// Version identity when the artifact has one. Episode files use their
    /// content hash as the immutable version, so this stays null there.
    /// </summary>
    public string? Version { get; init; }

    /// <summary>Draft record or episode directory the artifact belongs to.</summary>
    public string? RecordId { get; init; }

    /// <summary>SHA-256 of the exact evaluated bytes, lowercase hex.</summary>
    public required string ContentHash { get; init; }

    public static QaArtifact Create(
        string artifactId,
        string artifactType,
        string contentHash,
        string? version = null,
        string? recordId = null)
    {
        if (string.IsNullOrWhiteSpace(artifactId))
        {
            throw new ArgumentException("Artifact id is required.", nameof(artifactId));
        }

        var id = artifactId.Trim();
        if (id.Length > MaxIdLength)
        {
            throw new ArgumentException(
                $"Artifact id must be at most {MaxIdLength} characters.", nameof(artifactId));
        }

        var type = ArtifactTypes.Validate(artifactType);
        var hash = contentHash?.Trim();
        if (hash is null || hash.Length != 64 || !hash.All(character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new ArgumentException(
                "Content hash must be a lowercase SHA-256 hex digest.", nameof(contentHash));
        }

        return new QaArtifact
        {
            ArtifactId = id,
            ArtifactType = type,
            Version = Optional(version, nameof(version), 200),
            RecordId = Optional(recordId, nameof(recordId), MaxIdLength),
            ContentHash = hash,
        };
    }

    public void Validate()
    {
        _ = Create(ArtifactId, ArtifactType, ContentHash, Version, RecordId);
    }

    private static string? Optional(string? value, string parameter, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException(
                $"Value must be at most {maxLength} characters.", parameter);
        }

        return trimmed;
    }
}

/// <summary>One judged quality dimension with the evidence behind its score.</summary>
public sealed record QaJudgeDimension
{
    public const int MinScore = 1;
    public const int MaxScore = 5;

    public required string Name { get; init; }

    public required int Score { get; init; }

    public required string Evidence { get; init; }

    public static QaJudgeDimension Create(string name, int score, string evidence)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Dimension name is required.", nameof(name));
        }

        if (score is < MinScore or > MaxScore)
        {
            throw new ArgumentOutOfRangeException(
                nameof(score), score, $"Score must be between {MinScore} and {MaxScore}.");
        }

        if (string.IsNullOrWhiteSpace(evidence))
        {
            throw new ArgumentException("Dimension evidence is required.", nameof(evidence));
        }

        return new QaJudgeDimension
        {
            Name = name.Trim(),
            Score = score,
            Evidence = evidence.Trim(),
        };
    }
}

/// <summary>A model judgment and the provenance needed to reproduce it.</summary>
public sealed record QaJudgment
{
    public required string ProviderId { get; init; }

    public required string ModelId { get; init; }

    public required string RequestId { get; init; }

    public required string PromptVersion { get; init; }

    public required string PromptHash { get; init; }

    public required DateTimeOffset JudgedAt { get; init; }

    public required string Summary { get; init; }

    public required IReadOnlyList<QaJudgeDimension> Dimensions { get; init; }

    public TokenUsage? Usage { get; init; }

    /// <summary>Overall score, the mean of the dimension scores.</summary>
    public double Score => Dimensions.Count == 0
        ? 0
        : Dimensions.Average(dimension => dimension.Score);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ProviderId)
            || string.IsNullOrWhiteSpace(ModelId)
            || string.IsNullOrWhiteSpace(RequestId)
            || string.IsNullOrWhiteSpace(PromptVersion)
            || string.IsNullOrWhiteSpace(PromptHash)
            || string.IsNullOrWhiteSpace(Summary))
        {
            throw new InvalidDataException("The judge provenance is incomplete.");
        }

        if (Dimensions is null || Dimensions.Count == 0)
        {
            throw new InvalidDataException("The judge report has no dimensions.");
        }

        if (Dimensions.Any(dimension => dimension is null))
        {
            throw new InvalidDataException("The judge report has a null dimension.");
        }

        foreach (var dimension in Dimensions)
        {
            _ = QaJudgeDimension.Create(
                dimension.Name, dimension.Score, dimension.Evidence);
        }

        if (Dimensions.Select(dimension => dimension.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != Dimensions.Count)
        {
            throw new InvalidDataException("The judge report repeats a dimension.");
        }
    }
}

/// <summary>Deterministic checks over the evaluated text.</summary>
public sealed record QaDeterministicReport
{
    public required int WordCount { get; init; }

    public int? TargetWordCount { get; init; }

    public required IReadOnlyList<QaFinding> Findings { get; init; }

    public bool Passed => Findings.All(finding => finding.Severity != QaSeverity.Error);

    public int ErrorCount => Findings.Count(finding => finding.Severity == QaSeverity.Error);

    public int WarningCount => Findings.Count(finding => finding.Severity == QaSeverity.Warning);

    public void Validate()
    {
        if (WordCount < 0)
        {
            throw new InvalidDataException("The QA report has a negative word count.");
        }

        if (Findings is null || Findings.Any(finding => finding is null))
        {
            throw new InvalidDataException("The QA report has null findings.");
        }

        if (Findings.Any(finding =>
            string.IsNullOrWhiteSpace(finding.Code)
            || string.IsNullOrWhiteSpace(finding.Message)))
        {
            throw new InvalidDataException("The QA report has an incomplete finding.");
        }
    }
}

/// <summary>
/// One append-only QA report. Deterministic findings and model judgment are
/// kept separately so a score can never be mistaken for a checked fact.
/// </summary>
public sealed record QaReport
{
    public const int CurrentSchemaVersion = 1;
    public const int ReportIdMaxLength = 100;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string ReportId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required QaArtifact Artifact { get; init; }

    public required QaDeterministicReport Deterministic { get; init; }

    /// <summary>The model judgment, when a judge has run; null for deterministic-only reports.</summary>
    public QaJudgment? Judgment { get; init; }

    /// <summary>Creates and validates a report.</summary>
    public static QaReport Create(
        string reportId,
        DateTimeOffset createdAt,
        QaArtifact artifact,
        QaDeterministicReport deterministic,
        QaJudgment? judgment = null)
    {
        if (string.IsNullOrWhiteSpace(reportId))
        {
            throw new ArgumentException("Report id is required.", nameof(reportId));
        }

        var id = reportId.Trim();
        if (id.Length > ReportIdMaxLength
            || id.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '-')))
        {
            throw new ArgumentException(
                "Report id must contain only letters, digits and hyphens.",
                nameof(reportId));
        }

        ArgumentNullException.ThrowIfNull(artifact);
        artifact.Validate();
        ArgumentNullException.ThrowIfNull(deterministic);
        deterministic.Validate();
        judgment?.Validate();

        return new QaReport
        {
            ReportId = id,
            CreatedAt = createdAt,
            Artifact = artifact,
            Deterministic = deterministic,
            Judgment = judgment,
        };
    }

    /// <summary>Validates a report read from disk.</summary>
    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"QA report uses schema {SchemaVersion}; this build reads {CurrentSchemaVersion}.");
        }

        _ = Create(ReportId, CreatedAt, Artifact, Deterministic, Judgment);
    }
}

/// <summary>A compact row for review and comparison output.</summary>
public sealed record QaReportSummary(
    string ReportId,
    DateTimeOffset CreatedAt,
    string ArtifactId,
    string ArtifactType,
    string ContentHash,
    bool DeterministicPassed,
    int ErrorCount,
    int WarningCount,
    double? JudgeScore)
{
    public static QaReportSummary From(QaReport report) => new(
        report.ReportId,
        report.CreatedAt,
        report.Artifact.ArtifactId,
        report.Artifact.ArtifactType,
        report.Artifact.ContentHash,
        report.Deterministic.Passed,
        report.Deterministic.ErrorCount,
        report.Deterministic.WarningCount,
        report.Judgment?.Score);
}
