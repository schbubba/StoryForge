using System.Text.Json;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Stores and maps QA reports, calibrations and human reviews. An unknown
/// project reads as null.
/// </summary>
internal sealed class QaRecords
{
    private const int MaxNoteLength = 1000;

    private static readonly JsonSerializerOptions Serializer = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly QaStore _store;
    private readonly IProjectStore _projects;
    private readonly QaSummary _summary;

    public QaRecords(QaStore store, IProjectStore projects, QaSummary summary)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(summary);
        _store = store;
        _projects = projects;
        _summary = summary;
    }

    /// <summary>Stored reports for a project, or null for an unknown project.</summary>
    public QaReportListDto? ListReports(string projectId)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        return new QaReportListDto(Reports(projectId));
    }

    /// <summary>Runs deterministic QA, stores one report and returns it.</summary>
    public QaReportDto? RunReport(string projectId)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var summary = _summary.Summarize(projectId);
        var stored = _store.AddQaReport(
            projectId,
            JsonSerializer.Serialize(summary, Serializer));
        return new QaReportDto(stored.ReportId, projectId, summary, stored.CreatedAt);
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

    /// <summary>Stored reports for a project, newest first.</summary>
    public IReadOnlyList<QaReportDto> Reports(string projectId, int limit = 50) =>
        _store.ListQaReports(projectId, limit)
            .Select(report => new QaReportDto(
                report.ReportId,
                report.ProjectId,
                JsonSerializer.Deserialize<QaSummaryDto>(report.SummaryJson, Serializer)
                    ?? new QaSummaryDto(0, 0, 0, 0, []),
                report.CreatedAt))
            .ToArray();

    /// <summary>The latest calibration for a project, or null.</summary>
    public QaCalibrationDto? LatestCalibration(string projectId) =>
        Calibration(_store.LatestQaCalibration(projectId));

    /// <summary>The latest human review for a project, or null.</summary>
    public QaReviewDto? LatestReview(string projectId) =>
        Review(_store.LatestQaReview(projectId));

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
