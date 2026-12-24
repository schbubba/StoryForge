using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// The durable QA store. It reads and writes the QA reports, judgments,
/// calibrations and reviews, and the latest artifact of every family with its
/// decision. The latest-artifact read uses the run and artifact tables that
/// <see cref="WorkflowRunStore"/> creates, so open the run store on the same
/// file first.
/// </summary>
public sealed class QaStore
{
    private readonly string _connectionString;

    /// <summary>Opens or creates the store at one SQLite file.</summary>
    public QaStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
        }.ToString();
        Initialize();
    }

    /// <summary>The absolute database file.</summary>
    public string DatabasePath { get; }

    /// <summary>Creates the QA tables when they are absent.</summary>
    public void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS qa_reports (
                report_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                summary_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS qa_judgments (
                judgment_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                model TEXT NOT NULL,
                result TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS qa_calibrations (
                calibration_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                value REAL NOT NULL,
                actor TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS qa_reviews (
                review_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                decision TEXT NOT NULL,
                note TEXT NULL,
                actor TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();
        ArtifactSchema.EnsureSlotColumns(connection);
    }

    /// <summary>
    /// The latest workflow-step version of every project artifact family with
    /// its decision, ordered by family id. Report-generation rows are excluded
    /// from the existing QA and export gate. A family without a decision has a
    /// null decision.
    /// </summary>
    public IReadOnlyList<(ProjectArtifactRecord Artifact, ArtifactDecisionRecord? Decision)>
        ListLatestProjectArtifactsWithDecisions(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.project_id, a.artifact_id, a.version, a.artifact_type, a.status,
                   a.content_hash, a.run_id, a.step_id, a.attempt,
                   a.created_at,
                   COALESCE(r.media_type, a.media_type),
                   COALESCE(r.byte_length, a.byte_length),
                   COALESCE(r.relative_path, a.relative_path),
                   a.organization_id, a.producer_kind, a.report_generation_id,
                   a.file_name,
                   d.decision, d.comment, d.actor, d.decided_at
            FROM project_artifacts a
            LEFT JOIN run_artifacts r
              ON r.run_id = a.run_id AND r.step_id = a.step_id
             AND r.attempt = a.attempt AND r.slot = a.slot
            LEFT JOIN artifact_decisions d
              ON d.project_id = a.project_id AND d.artifact_id = a.artifact_id
                 AND d.version = a.version
            JOIN (
                SELECT artifact_id, MAX(version) AS version
                FROM project_artifacts
                WHERE project_id = $project AND producer_kind = 'workflow_step'
                GROUP BY artifact_id
            ) latest
              ON latest.artifact_id = a.artifact_id AND latest.version = a.version
            WHERE a.project_id = $project AND a.producer_kind = 'workflow_step'
            ORDER BY a.artifact_id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var rows = new List<(ProjectArtifactRecord, ArtifactDecisionRecord?)>();
        while (reader.Read())
        {
            var artifact = ProjectArtifactRow.Read(reader);
            var decision = reader.IsDBNull(17)
                ? null
                : new ArtifactDecisionRecord(
                    artifact.ProjectId,
                    artifact.ArtifactId,
                    artifact.Version,
                    reader.GetString(17),
                    reader.IsDBNull(18) ? null : reader.GetString(18),
                    reader.GetString(19),
                    ParseTimestamp(reader.GetString(20)));
            rows.Add((artifact, decision));
        }

        return rows;
    }

    /// <summary>Stores one deterministic QA report for a project.</summary>
    public QaReportRecord AddQaReport(string projectId, string summaryJson)
    {
        var report = new QaReportRecord(
            $"qa_{Guid.NewGuid():N}"[..35],
            projectId,
            summaryJson,
            DateTimeOffset.UtcNow);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO qa_reports (report_id, project_id, summary_json, created_at)
            VALUES ($id, $project, $summary, $now);
            """;
        command.Parameters.AddWithValue("$id", report.ReportId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$summary", summaryJson);
        command.Parameters.AddWithValue("$now", Timestamp(report.CreatedAt));
        command.ExecuteNonQuery();
        return report;
    }

    /// <summary>QA reports for a project, newest first.</summary>
    public IReadOnlyList<QaReportRecord> ListQaReports(string projectId, int limit = 50)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT report_id, project_id, summary_json, created_at FROM qa_reports
            WHERE project_id = $project ORDER BY created_at DESC, report_id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var reader = command.ExecuteReader();
        var reports = new List<QaReportRecord>();
        while (reader.Read())
        {
            reports.Add(new QaReportRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ParseTimestamp(reader.GetString(3))));
        }

        return reports;
    }

    /// <summary>Stores one model judgment for a project.</summary>
    public QaJudgmentRecord AddQaJudgment(string projectId, string model, string result)
    {
        var judgment = new QaJudgmentRecord(
            $"qj_{Guid.NewGuid():N}"[..35],
            projectId,
            model,
            result,
            DateTimeOffset.UtcNow);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO qa_judgments (judgment_id, project_id, model, result, created_at)
            VALUES ($id, $project, $model, $result, $now);
            """;
        command.Parameters.AddWithValue("$id", judgment.JudgmentId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$result", result);
        command.Parameters.AddWithValue("$now", Timestamp(judgment.CreatedAt));
        command.ExecuteNonQuery();
        return judgment;
    }

    /// <summary>The newest judgment for a project, or null.</summary>
    public QaJudgmentRecord? LatestQaJudgment(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT judgment_id, project_id, model, result, created_at FROM qa_judgments
            WHERE project_id = $project ORDER BY created_at DESC, judgment_id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new QaJudgmentRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                ParseTimestamp(reader.GetString(4)))
            : null;
    }

    /// <summary>Stores one QA calibration.</summary>
    public QaCalibrationRecord AddQaCalibration(
        string projectId,
        double value,
        string actor)
    {
        var calibration = new QaCalibrationRecord(
            $"qc_{Guid.NewGuid():N}"[..35],
            value,
            actor,
            DateTimeOffset.UtcNow);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO qa_calibrations (calibration_id, project_id, value, actor, created_at)
            VALUES ($id, $project, $value, $actor, $now);
            """;
        command.Parameters.AddWithValue("$id", calibration.CalibrationId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$now", Timestamp(calibration.CreatedAt));
        command.ExecuteNonQuery();
        return calibration;
    }

    /// <summary>The newest calibration for a project, or null.</summary>
    public QaCalibrationRecord? LatestQaCalibration(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT calibration_id, value, actor, created_at FROM qa_calibrations
            WHERE project_id = $project ORDER BY created_at DESC, calibration_id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new QaCalibrationRecord(
                reader.GetString(0),
                reader.GetDouble(1),
                reader.GetString(2),
                ParseTimestamp(reader.GetString(3)))
            : null;
    }

    /// <summary>Stores one human QA review.</summary>
    public QaReviewRecord AddQaReview(
        string projectId,
        string decision,
        string? note,
        string actor)
    {
        var review = new QaReviewRecord(
            $"qr_{Guid.NewGuid():N}"[..35],
            decision,
            note,
            actor,
            DateTimeOffset.UtcNow);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO qa_reviews (review_id, project_id, decision, note, actor, created_at)
            VALUES ($id, $project, $decision, $note, $actor, $now);
            """;
        command.Parameters.AddWithValue("$id", review.ReviewId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$decision", decision);
        command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$now", Timestamp(review.CreatedAt));
        command.ExecuteNonQuery();
        return review;
    }

    /// <summary>The newest QA review for a project, or null.</summary>
    public QaReviewRecord? LatestQaReview(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT review_id, decision, note, actor, created_at FROM qa_reviews
            WHERE project_id = $project ORDER BY created_at DESC, review_id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new QaReviewRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                ParseTimestamp(reader.GetString(4)))
            : null;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
