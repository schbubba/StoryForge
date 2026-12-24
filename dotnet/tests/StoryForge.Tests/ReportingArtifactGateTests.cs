using System.Text;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Exports;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Uploads;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;

namespace StoryForge.Tests;

/// <summary>
/// The existing project QA and Markdown export gate keeps workflow-step
/// artifacts and excludes report-generation rows.
/// </summary>
public sealed class ReportingArtifactGateTests
{
    [Fact]
    public void Report_generation_rows_are_excluded_from_qa_gate_and_project_export()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Gate test", null);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                """{"title":"Workflow"}""");
            var family = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(
                project.ProjectId,
                family,
                1,
                "approved",
                null,
                "tester");
            var createdAt = DateTimeOffset.UtcNow;
            store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-family",
                "gen_pending",
                "report",
                "application/pdf",
                "report.pdf",
                Encoding.UTF8.GetBytes("REPORT-BYTES-MARKER"),
                createdAt);
            store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-rejected",
                "gen_rejected",
                "report",
                "application/pdf",
                "rejected.pdf",
                Encoding.UTF8.GetBytes("REJECTED-REPORT-MARKER"),
                createdAt);
            store.RecordArtifactDecision(
                project.ProjectId,
                "report-rejected",
                1,
                "rejected",
                null,
                "tester");

            var qa = new QaStore(database);
            var latest = qa.ListLatestProjectArtifactsWithDecisions(project.ProjectId);
            var row = Assert.Single(latest);
            Assert.Equal(family, row.Artifact.ArtifactId);
            Assert.Equal(ArtifactProducerKinds.WorkflowStep, row.Artifact.ProducerKind);
            Assert.Equal("approved", row.Decision!.Decision);
            var summary = new QaSummary(qa).Summarize(project.ProjectId);
            Assert.Equal(1, summary.ArtifactFamilies);
            Assert.Equal(1, summary.Approved);
            Assert.Equal(0, summary.Pending);
            Assert.Equal(0, summary.Rejected);
            Assert.Empty(summary.Blockers);

            var uploads = new ProjectUploadStore(database);
            var artifacts = new ArtifactApi(store, projects, uploads);
            var list = artifacts.List(project.ProjectId)!;
            Assert.Equal(3, list.Total);
            Assert.Contains(list.Families, item => item.ArtifactId == "report-family");
            Assert.Contains(list.Families, item => item.ArtifactId == "report-rejected");

            var exports = new ExportService(projects, artifacts, qa, uploads, data);
            var export = exports.Create(project.ProjectId);
            Assert.NotNull(export);
            var file = exports.Get(export!.ExportId);
            Assert.NotNull(file);
            var text = Encoding.UTF8.GetString(file!.Bytes);
            Assert.Contains("Workflow", text, StringComparison.Ordinal);
            Assert.DoesNotContain("REPORT-BYTES-MARKER", text, StringComparison.Ordinal);
            Assert.DoesNotContain("REJECTED-REPORT-MARKER", text, StringComparison.Ordinal);
            Assert.DoesNotContain("report-family", text, StringComparison.Ordinal);
            Assert.DoesNotContain("report-rejected", text, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void Workflow_step_gate_still_blocks_until_approved()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Existing gate", null);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                """{"title":"Existing"}""");
            var family = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var qa = new QaStore(database);
            var uploads = new ProjectUploadStore(database);
            var artifacts = new ArtifactApi(store, projects, uploads);
            var exports = new ExportService(projects, artifacts, qa, uploads, data);

            var summary = new QaSummary(qa).Summarize(project.ProjectId);
            var blocker = Assert.Single(summary.Blockers);
            Assert.Equal("artifact-not-approved", blocker.Code);
            Assert.Equal(family, blocker.ArtifactId);
            Assert.Throws<ExportBlockedException>(() => exports.Create(project.ProjectId));

            store.RecordArtifactDecision(
                project.ProjectId,
                family,
                1,
                "approved",
                null,
                "tester");
            Assert.Empty(new QaSummary(qa).Summarize(project.ProjectId).Blockers);
            var export = exports.Create(project.ProjectId);
            Assert.NotNull(export);
            var file = exports.Get(export!.ExportId);
            Assert.NotNull(file);
            Assert.Contains(
                "Existing",
                Encoding.UTF8.GetString(file!.Bytes),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void Higher_report_version_does_not_replace_the_latest_workflow_version()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Same family", null);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                """{"title":"Workflow"}""");
            var family = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(
                project.ProjectId,
                family,
                1,
                "approved",
                null,
                "tester");
            var report = store.AddReportGenerationArtifact(
                project.ProjectId,
                family,
                "gen_same_family",
                "report",
                "application/pdf",
                "report.pdf",
                Encoding.UTF8.GetBytes("SAME-FAMILY-REPORT-MARKER"),
                DateTimeOffset.UtcNow);
            Assert.Equal(2, report.Version);

            var qa = new QaStore(database);
            var row = Assert.Single(
                qa.ListLatestProjectArtifactsWithDecisions(project.ProjectId));
            Assert.Equal(1, row.Artifact.Version);
            Assert.Equal(ArtifactProducerKinds.WorkflowStep, row.Artifact.ProducerKind);
            Assert.Equal("approved", row.Decision!.Decision);
            Assert.Empty(new QaSummary(qa).Summarize(project.ProjectId).Blockers);

            var uploads = new ProjectUploadStore(database);
            var artifacts = new ArtifactApi(store, projects, uploads);
            var exports = new ExportService(projects, artifacts, qa, uploads, data);
            var export = exports.Create(project.ProjectId);
            var text = Encoding.UTF8.GetString(exports.Get(export!.ExportId)!.Bytes);
            Assert.Contains("Workflow", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SAME-FAMILY-REPORT-MARKER", text, StringComparison.Ordinal);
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
            $"storyforge-reporting-gate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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
