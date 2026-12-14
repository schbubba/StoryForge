using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>The QA store keeps its rows when the host reopens the database.</summary>
public sealed class QaStoreTests
{
    [Fact]
    public void Reopening_the_database_keeps_a_qa_report()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            _ = new WorkflowRunStore(database);
            var qa = new QaStore(database);
            var report = qa.AddQaReport("project_reopen", "{\"artifactFamilies\":0}");

            // Close every pooled connection, as a host restart does, then open
            // the same file again with both stores.
            SqliteConnection.ClearAllPools();

            var runs = new WorkflowRunStore(database);
            var reopened = new QaStore(database);
            var stored = reopened.ListQaReports("project_reopen");

            Assert.Empty(runs.ListRuns());

            Assert.Single(stored);
            Assert.Equal(report.ReportId, stored[0].ReportId);
            Assert.Equal(report.SummaryJson, stored[0].SummaryJson);
            Assert.Equal(report.CreatedAt, stored[0].CreatedAt);
            Assert.Empty(reopened.ListQaReports("project_other"));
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
