using System.Text.Json;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Projects;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Runs deterministic QA over the project's latest artifact versions, stores
/// each report, and records model judgments, calibrations and human reviews.
/// The same project state always produces the same summary and blockers.
/// </summary>
public sealed class QaApi
{
    private const int MaxNoteLength = 1000;

    private static readonly JsonSerializerOptions Serializer = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly WorkflowRunStore _store;
    private readonly IProjectStore _projects;
    private readonly IQaJudge _judge;
    private readonly TimeSpan _judgmentTimeout;

    /// <param name="runtimeTimeout">
    /// The runtime timeout. Each judgment runs to a deadline 250 ms inside it
    /// (half of it at or below 500 ms), so a slow runtime answers 504 rather
    /// than 502.
    /// </param>
    public QaApi(
        WorkflowRunStore store,
        IProjectStore projects,
        IQaJudge judge,
        TimeSpan runtimeTimeout)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(judge);
        _store = store;
        _projects = projects;
        _judge = judge;
        _judgmentTimeout = JudgeTimeout(runtimeTimeout);
    }

    /// <summary>The deadline derived from the runtime timeout, for tests.</summary>
    internal TimeSpan JudgmentTimeout => _judgmentTimeout;

    /// <summary>Stored reports for a project, or null for an unknown project.</summary>
    public QaReportListDto? ListReports(string projectId)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        return new QaReportListDto(ReportDtos(projectId));
    }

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
            Gate(summary),
            summary,
            ReportDtos(projectId, 10),
            LatestJudgment(projectId),
            Calibration(_store.LatestQaCalibration(projectId)),
            Review(_store.LatestQaReview(projectId)));
    }

    /// <summary>Runs deterministic QA, stores one report and returns it.</summary>
    public QaReportDto? RunReport(string projectId)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var summary = Summarize(projectId);
        var stored = _store.AddQaReport(
            projectId,
            JsonSerializer.Serialize(summary, Serializer));
        return new QaReportDto(stored.ReportId, projectId, summary, stored.CreatedAt);
    }

    /// <summary>Evaluates the gate without storing a report.</summary>
    public QaGateDto? EvaluateGate(string projectId) =>
        _projects.Get(projectId) is null ? null : Gate(Summarize(projectId));

    /// <summary>
    /// Derives the deadline for one judgment from the runtime timeout. The
    /// deadline sits 250 ms inside that timeout (half of it at or below
    /// 500 ms), so a slow runtime answers 504 instead of 502. An infinite
    /// runtime timeout stays infinite.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The timeout is zero or negative and not infinite.
    /// </exception>
    internal static TimeSpan JudgeTimeout(TimeSpan runtimeTimeout)
    {
        if (runtimeTimeout == Timeout.InfiniteTimeSpan)
        {
            return Timeout.InfiniteTimeSpan;
        }

        if (runtimeTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(runtimeTimeout));
        }

        // Never return zero for a tiny but valid timeout; the constructor
        // requires a positive deadline.
        var deadline = runtimeTimeout > TimeSpan.FromMilliseconds(500)
            ? runtimeTimeout - TimeSpan.FromMilliseconds(250)
            : runtimeTimeout / 2;
        return deadline > TimeSpan.Zero ? deadline : TimeSpan.FromTicks(1);
    }

    /// <summary>
    /// Runs one bounded model judgment to the deadline from
    /// <see cref="JudgeTimeout"/>. A timeout answers 504 rather than 502 and
    /// stores nothing, so no partial success is recorded.
    /// </summary>
    public async Task<QaJudgmentDto?> JudgeAsync(
        string projectId,
        QaJudgmentRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var summary = Summarize(projectId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_judgmentTimeout != Timeout.InfiniteTimeSpan)
        {
            timeout.CancelAfter(_judgmentTimeout);
        }
        try
        {
            var result = await _judge.JudgeAsync(projectId, summary, request.Model, timeout.Token)
                .ConfigureAwait(false);
            var stored = _store.AddQaJudgment(
                projectId,
                result.Model,
                result.Result);
            return new QaJudgmentDto(
                stored.JudgmentId,
                projectId,
                stored.Model,
                stored.Result,
                stored.CreatedAt);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new QaJudgeTimeoutException(
                "The model judgment did not finish inside its time limit.");
        }
    }

    /// <summary>Records one calibration value from 0 to 1, or null for an unknown project.</summary>
    public QaCalibrationDto? Calibrate(string projectId, QaCalibrationRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Value is not (>= 0 and <= 1))
        {
            throw new ArgumentException("value must be a number from 0 to 1.");
        }

        var actor = Actor(request.Actor);
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        return Calibration(_store.AddQaCalibration(projectId, request.Value.Value, actor))!;
    }

    /// <summary>Records one human review, or null for an unknown project.</summary>
    public QaReviewDto? Review(string projectId, QaReviewRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decision = request.Decision?.Trim().ToLowerInvariant();
        if (decision is not ("approved" or "rejected" or "changes_requested"))
        {
            throw new ArgumentException(
                "decision must be 'approved', 'rejected' or 'changes_requested'.");
        }

        var actor = Actor(request.Actor);
        var note = Note(request.Note);
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        return Review(_store.AddQaReview(projectId, decision, note, actor))!;
    }

    /// <summary>Summarizes the latest version of every artifact family in one pass.</summary>
    public QaSummaryDto Summarize(string projectId)
    {
        var latest = _store.ListLatestProjectArtifacts(projectId);
        var approved = 0;
        var rejected = 0;
        var pending = 0;
        var blockers = new List<QaBlockerDto>();
        foreach (var artifact in latest)
        {
            var decision = _store.GetArtifactDecision(
                projectId,
                artifact.ArtifactId,
                artifact.Version);
            if (decision is null)
            {
                pending++;
                blockers.Add(new QaBlockerDto(
                    "artifact-not-approved",
                    artifact.ArtifactId,
                    artifact.Version,
                    $"Artifact '{artifact.ArtifactId}@{artifact.Version}' has no decision."));
            }
            else if (decision.Decision == "approved")
            {
                approved++;
            }
            else
            {
                rejected++;
                blockers.Add(new QaBlockerDto(
                    "artifact-rejected",
                    artifact.ArtifactId,
                    artifact.Version,
                    $"Artifact '{artifact.ArtifactId}@{artifact.Version}' was rejected."));
            }
        }

        return new QaSummaryDto(
            latest.Count,
            approved,
            rejected,
            pending,
            blockers);
    }

    private static QaGateDto Gate(QaSummaryDto summary) =>
        new(summary.Blockers.Count == 0, summary.Blockers);

    private IReadOnlyList<QaReportDto> ReportDtos(string projectId, int limit = 50) =>
        _store.ListQaReports(projectId, limit)
            .Select(report => new QaReportDto(
                report.ReportId,
                report.ProjectId,
                JsonSerializer.Deserialize<QaSummaryDto>(report.SummaryJson, Serializer)
                    ?? new QaSummaryDto(0, 0, 0, 0, []),
                report.CreatedAt))
            .ToArray();

    private QaJudgmentDto? LatestJudgment(string projectId) =>
        _store.LatestQaJudgment(projectId) is { } judgment
            ? new QaJudgmentDto(
                judgment.JudgmentId,
                judgment.ProjectId,
                judgment.Model,
                judgment.Result,
                judgment.CreatedAt)
            : null;

    private static QaCalibrationDto? Calibration(QaCalibrationRecord? calibration) =>
        calibration is null
            ? null
            : new QaCalibrationDto(
                calibration.CalibrationId,
                calibration.Value,
                calibration.Actor,
                calibration.CreatedAt);

    private static QaReviewDto? Review(QaReviewRecord? review) =>
        review is null
            ? null
            : new QaReviewDto(
                review.ReviewId,
                review.Decision,
                review.Note,
                review.Actor,
                review.CreatedAt);

    private static string Actor(string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("actor is required.");
        }

        return actor.Trim();
    }

    private static string? Note(string? note)
    {
        if (note is null)
        {
            return null;
        }

        var text = note.Trim();
        if (text.Length > MaxNoteLength)
        {
            throw new ArgumentException("note must be 1000 characters or fewer.");
        }

        return text.Length == 0 ? null : text;
    }
}
