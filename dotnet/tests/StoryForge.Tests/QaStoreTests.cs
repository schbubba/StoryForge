using System.Diagnostics;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>The QA store keeps its rows when the host reopens the database.</summary>
public sealed class QaStoreTests
{
    private static readonly DateTimeOffset SplitTimestamp =
        new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reopening_the_database_keeps_every_qa_record()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            _ = new WorkflowRunStore(database);
            var qa = new QaStore(database);
            var report = qa.AddQaReport("project_reopen", "{\"artifactFamilies\":0}");
            var judgment = qa.AddQaJudgment("project_reopen", "model-reopen", "{\"score\":4}");
            var calibration = qa.AddQaCalibration("project_reopen", 0.8, "tester");
            var review = qa.AddQaReview(
                "project_reopen",
                "changes_requested",
                "Tighten the ending.",
                "tester");

            // Close every pooled connection, as a host restart does, then open
            // the same file again with both stores.
            SqliteConnection.ClearAllPools();

            var runs = new WorkflowRunStore(database);
            var reopened = new QaStore(database);

            Assert.Empty(runs.ListRuns());

            var storedReports = reopened.ListQaReports("project_reopen");
            Assert.Single(storedReports);
            Assert.Equal(report.ReportId, storedReports[0].ReportId);
            Assert.Equal(report.SummaryJson, storedReports[0].SummaryJson);
            Assert.Equal(report.CreatedAt, storedReports[0].CreatedAt);

            var storedJudgment = reopened.LatestQaJudgment("project_reopen");
            Assert.NotNull(storedJudgment);
            Assert.Equal(judgment.JudgmentId, storedJudgment.JudgmentId);
            Assert.Equal(judgment.Model, storedJudgment.Model);
            Assert.Equal(judgment.Result, storedJudgment.Result);

            var storedCalibration = reopened.LatestQaCalibration("project_reopen");
            Assert.NotNull(storedCalibration);
            Assert.Equal(calibration.CalibrationId, storedCalibration.CalibrationId);
            Assert.Equal(calibration.Value, storedCalibration.Value);
            Assert.Equal(calibration.Actor, storedCalibration.Actor);

            var storedReview = reopened.LatestQaReview("project_reopen");
            Assert.NotNull(storedReview);
            Assert.Equal(review.ReviewId, storedReview.ReviewId);
            Assert.Equal(review.Decision, storedReview.Decision);
            Assert.Equal(review.Note, storedReview.Note);

            Assert.Empty(reopened.ListQaReports("project_other"));
            Assert.Null(reopened.LatestQaJudgment("project_other"));
            Assert.Null(reopened.LatestQaCalibration("project_other"));
            Assert.Null(reopened.LatestQaReview("project_other"));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void The_latest_qa_reads_return_the_newest_row()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            _ = new WorkflowRunStore(database);
            var qa = new QaStore(database);

            var olderJudgment = qa.AddQaJudgment("project_latest", "model-old", "{\"score\":1}");
            var olderCalibration = qa.AddQaCalibration("project_latest", 0.2, "first");
            var olderReview = qa.AddQaReview("project_latest", "rejected", "Too slow.", "first");

            // The reads order by created_at and then fall back to a random id.
            // Wait for the clock to pass the older rows, so this test cannot
            // rest on that tie-break.
            WaitForClock();

            var judgment = qa.AddQaJudgment("project_latest", "model-new", "{\"score\":5}");
            var calibration = qa.AddQaCalibration("project_latest", 0.9, "second");
            var review = qa.AddQaReview("project_latest", "approved", "Good now.", "second");

            // Guard the space above: every newer row is stamped after every
            // older row, so newest-wins cannot rest on the random id tie-break.
            var olderStamps = new[]
            {
                olderJudgment.CreatedAt,
                olderCalibration.CreatedAt,
                olderReview.CreatedAt,
            };
            var newerStamps = new[]
            {
                judgment.CreatedAt,
                calibration.CreatedAt,
                review.CreatedAt,
            };
            foreach (var newer in newerStamps)
            {
                foreach (var older in olderStamps)
                {
                    Assert.True(newer > older);
                }
            }

            var storedJudgment = qa.LatestQaJudgment("project_latest");
            Assert.NotNull(storedJudgment);
            Assert.Equal(judgment.JudgmentId, storedJudgment.JudgmentId);
            Assert.Equal(judgment.Model, storedJudgment.Model);
            Assert.Equal(judgment.CreatedAt, storedJudgment.CreatedAt);

            var storedCalibration = qa.LatestQaCalibration("project_latest");
            Assert.NotNull(storedCalibration);
            Assert.Equal(calibration.CalibrationId, storedCalibration.CalibrationId);
            Assert.Equal(calibration.Value, storedCalibration.Value);
            Assert.Equal(calibration.CreatedAt, storedCalibration.CreatedAt);

            var storedReview = qa.LatestQaReview("project_latest");
            Assert.NotNull(storedReview);
            Assert.Equal(review.ReviewId, storedReview.ReviewId);
            Assert.Equal(review.Decision, storedReview.Decision);
            Assert.Equal(review.CreatedAt, storedReview.CreatedAt);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void A_database_written_before_the_store_split_still_reads_and_writes()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            CreatePreSplitDatabase(database);

            var runs = new WorkflowRunStore(database);
            var qa = new QaStore(database);

            Assert.Empty(runs.ListRuns());

            var reports = qa.ListQaReports("project_split");
            Assert.Single(reports);
            Assert.Equal("qa_old_report", reports[0].ReportId);
            Assert.Equal("{\"artifactFamilies\":0}", reports[0].SummaryJson);
            Assert.Equal(SplitTimestamp, reports[0].CreatedAt);

            var judgment = qa.LatestQaJudgment("project_split");
            Assert.NotNull(judgment);
            Assert.Equal("qj_old", judgment.JudgmentId);
            Assert.Equal("model-old", judgment.Model);
            Assert.Equal("{\"score\":2}", judgment.Result);
            Assert.Equal(SplitTimestamp, judgment.CreatedAt);

            var calibration = qa.LatestQaCalibration("project_split");
            Assert.NotNull(calibration);
            Assert.Equal("qc_old", calibration.CalibrationId);
            Assert.Equal(0.4, calibration.Value);
            Assert.Equal("old-actor", calibration.Actor);
            Assert.Equal(SplitTimestamp, calibration.CreatedAt);

            var review = qa.LatestQaReview("project_split");
            Assert.NotNull(review);
            Assert.Equal("qr_old", review.ReviewId);
            Assert.Equal("approved", review.Decision);
            Assert.Equal("Looks fine.", review.Note);
            Assert.Equal(SplitTimestamp, review.CreatedAt);

            var added = qa.AddQaReport("project_split", "{\"artifactFamilies\":1}");
            var written = qa.ListQaReports("project_split");
            Assert.Equal(2, written.Count);
            Assert.Equal(added.ReportId, written[0].ReportId);
            Assert.Equal(added.SummaryJson, written[0].SummaryJson);
            Assert.Equal(added.CreatedAt, written[0].CreatedAt);
        }
        finally
        {
            Delete(data);
        }
    }

    /// <summary>
    /// Writes the `qa_*` schema and one row per table as the store left it
    /// before #559 moved the tables into <see cref="QaStore"/>.
    /// </summary>
    private static void CreatePreSplitDatabase(string database)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE qa_reports (
                report_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                summary_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE qa_judgments (
                judgment_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                model TEXT NOT NULL,
                result TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE qa_calibrations (
                calibration_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                value REAL NOT NULL,
                actor TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE qa_reviews (
                review_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                decision TEXT NOT NULL,
                note TEXT NULL,
                actor TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            INSERT INTO qa_reports (report_id, project_id, summary_json, created_at)
            VALUES ('qa_old_report', 'project_split', '{"artifactFamilies":0}',
                    '2026-12-01T10:00:00.0000000+00:00');
            INSERT INTO qa_judgments (judgment_id, project_id, model, result, created_at)
            VALUES ('qj_old', 'project_split', 'model-old', '{"score":2}',
                    '2026-12-01T10:00:00.0000000+00:00');
            INSERT INTO qa_calibrations
                (calibration_id, project_id, value, actor, created_at)
            VALUES ('qc_old', 'project_split', 0.4, 'old-actor',
                    '2026-12-01T10:00:00.0000000+00:00');
            INSERT INTO qa_reviews
                (review_id, project_id, decision, note, actor, created_at)
            VALUES ('qr_old', 'project_split', 'approved', 'Looks fine.', 'old-actor',
                    '2026-12-01T10:00:00.0000000+00:00');
            """;
        command.ExecuteNonQuery();
    }

    private static void WaitForClock()
    {
        var before = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        while (DateTimeOffset.UtcNow <= before)
        {
            Assert.True(
                clock.Elapsed < TimeSpan.FromSeconds(1),
                "The system clock did not advance.");
            Thread.Sleep(1);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-qa-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
