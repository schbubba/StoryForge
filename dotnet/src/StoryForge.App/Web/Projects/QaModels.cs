namespace StoryForge.App.Web.Projects;

/// <summary>One reason the QA gate is not ready.</summary>
public sealed record QaBlockerDto(
    string Code,
    string ArtifactId,
    int Version,
    string Message);

/// <summary>A deterministic QA result for the current project state.</summary>
public sealed record QaSummaryDto(
    int ArtifactFamilies,
    int Approved,
    int Rejected,
    int Pending,
    IReadOnlyList<QaBlockerDto> Blockers);

/// <summary>One stored QA report.</summary>
public sealed record QaReportDto(
    string ReportId,
    string ProjectId,
    QaSummaryDto Summary,
    DateTimeOffset CreatedAt);

/// <summary>Stored QA reports for one project, newest first.</summary>
public sealed record QaReportListDto(IReadOnlyList<QaReportDto> Reports);

/// <summary>The gate state and every open blocker.</summary>
public sealed record QaGateDto(bool Ready, IReadOnlyList<QaBlockerDto> Blockers);

/// <summary>The QA summary plus the latest judgment, calibration and review.</summary>
public sealed record QaStatusDto(
    string ProjectId,
    QaGateDto Gate,
    QaSummaryDto Summary,
    IReadOnlyList<QaReportDto> Reports,
    QaJudgmentDto? LatestJudgment,
    QaCalibrationDto? LatestCalibration,
    QaReviewDto? LatestReview);

/// <summary>One model judgment request.</summary>
public sealed record QaJudgmentRequestDto(string? Model);

/// <summary>One stored model judgment.</summary>
public sealed record QaJudgmentDto(
    string JudgmentId,
    string ProjectId,
    string Model,
    string Result,
    DateTimeOffset CreatedAt);

/// <summary>One calibration request.</summary>
public sealed record QaCalibrationRequestDto(double? Value, string? Actor);

/// <summary>One stored calibration.</summary>
public sealed record QaCalibrationDto(
    string CalibrationId,
    double Value,
    string Actor,
    DateTimeOffset CreatedAt);

/// <summary>One human QA review request.</summary>
public sealed record QaReviewRequestDto(string? Decision, string? Note, string? Actor);

/// <summary>One stored human QA review.</summary>
public sealed record QaReviewDto(
    string ReviewId,
    string Decision,
    string? Note,
    string Actor,
    DateTimeOffset CreatedAt);

/// <summary>Raised when a model judgment does not finish inside its time limit.</summary>
public sealed class QaJudgeTimeoutException : Exception
{
    public QaJudgeTimeoutException(string message)
        : base(message)
    {
    }
}
