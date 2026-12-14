using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>The QA store keeps its rows when the host reopens the database.</summary>
public sealed class QaStoreTests
{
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
