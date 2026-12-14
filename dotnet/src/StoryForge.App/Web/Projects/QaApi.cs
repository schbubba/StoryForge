using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Runs deterministic QA over the project's latest artifact versions, stores
/// each report, and records model judgments, calibrations and human reviews.
/// The same project state always produces the same summary and blockers.
/// </summary>
public sealed class QaApi
{
    private readonly IProjectStore _projects;
    private readonly QaSummary _summary;
    private readonly QaJudgments _judgments;
    private readonly QaRecords _records;

    /// <param name="runtimeTimeout">
    /// The runtime timeout. Each judgment runs to a deadline 250 ms inside it
    /// (half of it at or below 500 ms), so a slow runtime answers 504 rather
    /// than 502.
    /// </param>
    public QaApi(
        QaStore qa,
        IProjectStore projects,
        IQaJudge judge,
        TimeSpan runtimeTimeout)
    {
        ArgumentNullException.ThrowIfNull(qa);
        ArgumentNullException.ThrowIfNull(projects);
        _projects = projects;
        _summary = new QaSummary(qa);
        _judgments = new QaJudgments(qa, projects, judge, _summary, runtimeTimeout);
        _records = new QaRecords(qa, projects, _summary);
    }

    /// <summary>Stored reports for a project, or null for an unknown project.</summary>
    public QaReportListDto? ListReports(string projectId) => _records.ListReports(projectId);

    /// <summary>Gate state and latest records, or null for an unknown project.</summary>
    public QaStatusDto? Status(string projectId)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var summary = Summarize(projectId);
        return new QaStatusDto(
            projectId,
            QaSummary.Gate(summary),
            summary,
            _records.Reports(projectId, 10),
            _judgments.LatestJudgment(projectId),
            _records.LatestCalibration(projectId),
            _records.LatestReview(projectId));
    }

    /// <summary>Runs deterministic QA, stores one report and returns it.</summary>
    public QaReportDto? RunReport(string projectId) => _records.RunReport(projectId);

    /// <summary>Evaluates the gate without storing a report.</summary>
    public QaGateDto? EvaluateGate(string projectId) =>
        _projects.Get(projectId) is null
            ? null
            : QaSummary.Gate(Summarize(projectId));

    /// <summary>
    /// Runs one bounded model judgment to the deadline inside the runtime
    /// timeout. A timeout answers 504 rather than 502 and stores nothing, so
    /// no partial success is recorded.
    /// </summary>
    public Task<QaJudgmentDto?> JudgeAsync(
        string projectId,
        QaJudgmentRequestDto request,
        CancellationToken cancellationToken) =>
        _judgments.JudgeAsync(projectId, request, cancellationToken);

    /// <summary>Records one calibration value from 0 to 1, or null for an unknown project.</summary>
    public QaCalibrationDto? Calibrate(string projectId, QaCalibrationRequestDto request) =>
        _records.Calibrate(projectId, request);

    /// <summary>Records one human review, or null for an unknown project.</summary>
    public QaReviewDto? Review(string projectId, QaReviewRequestDto request) =>
        _records.Review(projectId, request);

    /// <summary>Summarizes the latest version of every artifact family in one pass.</summary>
    public QaSummaryDto Summarize(string projectId) => _summary.Summarize(projectId);
}
