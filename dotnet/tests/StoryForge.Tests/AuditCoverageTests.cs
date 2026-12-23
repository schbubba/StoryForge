using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Web;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.Tests;

/// <summary>
/// Host endpoint audit coverage for #969: uploads, exports, review/revision,
/// QA, batch, connection, provider, backup, diagnostics and lifecycle events.
/// </summary>
public sealed class AuditCoverageTests
{
    [Fact]
    public async Task Host_records_new_security_events_without_content_or_secrets()
    {
        var data = TemporaryDirectory();
        try
        {
            var (projectId, artifactId) = Seed(data);
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var upload = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("private-upload.md", "text/markdown", "# Secret upload content"u8.ToArray()));
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
            using var uploadJson = JsonDocument.Parse(await upload.Content.ReadAsStringAsync());
            var uploadId = uploadJson.RootElement.GetProperty("artifactId").GetString()!;
            using var downloadUpload = await client.GetAsync(
                $"/api/projects/{projectId}/uploads/{uploadId}");
            Assert.Equal(HttpStatusCode.OK, downloadUpload.StatusCode);

            using var decision = await client.PostAsJsonAsync(
                $"/api/artifacts/{artifactId}/versions/1/decision?projectId={projectId}",
                new
                {
                    decision = "approved",
                    comment = "SECRET-COMMENT-VALUE",
                    actor = "tester",
                });
            Assert.Equal(HttpStatusCode.OK, decision.StatusCode);

            using var rating = await client.PostAsJsonAsync(
                $"/api/artifacts/{artifactId}/versions/1/ratings?projectId={projectId}",
                new { score = 4, note = "SECRET-RATING-NOTE", actor = "tester" });
            Assert.Equal(HttpStatusCode.Created, rating.StatusCode);

            using var report = await client.PostAsync(
                $"/api/projects/{projectId}/qa/reports",
                null);
            Assert.Equal(HttpStatusCode.Created, report.StatusCode);
            using var reports = await client.GetAsync($"/api/projects/{projectId}/qa");
            Assert.Equal(HttpStatusCode.OK, reports.StatusCode);
            using var calibration = await client.PostAsJsonAsync(
                $"/api/projects/{projectId}/qa/calibration",
                new { value = 0.8, actor = "tester" });
            Assert.Equal(HttpStatusCode.Created, calibration.StatusCode);
            using var review = await client.PostAsJsonAsync(
                $"/api/projects/{projectId}/qa/reviews",
                new
                {
                    decision = "changes_requested",
                    note = "SECRET-QA-NOTE",
                    actor = "tester",
                });
            Assert.Equal(HttpStatusCode.Created, review.StatusCode);

            using var export = await client.PostAsync(
                $"/api/projects/{projectId}/exports",
                null);
            Assert.Equal(HttpStatusCode.Created, export.StatusCode);
            using var exportJson = JsonDocument.Parse(await export.Content.ReadAsStringAsync());
            var exportId = exportJson.RootElement.GetProperty("exportId").GetString()!;
            using var exportDownload = await client.GetAsync($"/api/exports/{exportId}");
            Assert.Equal(HttpStatusCode.OK, exportDownload.StatusCode);

            using var backup = await client.PostAsync("/api/settings/backups", null);
            Assert.Equal(HttpStatusCode.Created, backup.StatusCode);

            using var diagnostics = await client.PostAsync("/api/settings/diagnostics", null);
            Assert.Equal(HttpStatusCode.OK, diagnostics.StatusCode);
            using var diagnosticsJson = JsonDocument.Parse(
                await diagnostics.Content.ReadAsStringAsync());
            var bundleId = diagnosticsJson.RootElement.GetProperty("bundleId").GetString()!;
            using var bundleDownload = await client.GetAsync(
                $"/api/settings/diagnostics/{bundleId}");
            Assert.Equal(HttpStatusCode.OK, bundleDownload.StatusCode);

            using var validation = await client.PostAsJsonAsync(
                "/api/workflows/validate",
                new { path = "example-story" });
            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            using var auditResponse = await client.GetAsync("/api/audit/events?limit=200");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var auditText = await auditResponse.Content.ReadAsStringAsync();
            using var audit = JsonDocument.Parse(auditText);
            var items = audit.RootElement.GetProperty("items")
                .EnumerateArray()
                .ToArray();
            var byType = items
                .GroupBy(item => item.GetProperty("eventType").GetString()!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            foreach (var expected in new[]
                     {
                         "project.file.uploaded",
                         "project.file.downloaded",
                         "artifact.review.decided",
                         "artifact.rating.recorded",
                         "qa.report.created",
                         "qa.report.read",
                         "qa.calibration.recorded",
                         "qa.review.recorded",
                         "project.export.created",
                         "project.export.downloaded",
                         "host.backup.created",
                         "diagnostics.bundle.created",
                         "diagnostics.bundle.read",
                         "workflow.package.validated",
                     })
            {
                Assert.True(byType.ContainsKey(expected), $"Missing audit event {expected}");
            }

            Assert.Equal(
                "approved",
                byType["artifact.review.decided"]
                    .GetProperty("metadata").GetProperty("decision").GetString());
            Assert.True(
                byType["artifact.review.decided"]
                    .GetProperty("metadata").GetProperty("hasComment").GetBoolean());
            Assert.True(
                byType["qa.review.recorded"]
                    .GetProperty("metadata").GetProperty("hasNote").GetBoolean());
            Assert.Equal(
                uploadId,
                byType["project.file.uploaded"]
                    .GetProperty("target").GetProperty("id").GetString());
            foreach (var rawSecret in new[]
                     {
                         "SECRET-COMMENT-VALUE",
                         "SECRET-RATING-NOTE",
                         "SECRET-QA-NOTE",
                         "# Secret upload content",
                         "Secret artifact content",
                         "private-upload.md",
                     })
            {
                Assert.DoesNotContain(rawSecret, auditText, StringComparison.Ordinal);
            }

            using var backupsBefore = JsonDocument.Parse(
                await client.GetStringAsync("/api/settings/backups"));
            var backupCount = backupsBefore.RootElement
                .GetProperty("backups").GetArrayLength();

            var auditPath = Path.Combine(data, "audit.db");
            File.Move(auditPath, auditPath + ".bak");
            Directory.CreateDirectory(auditPath);
            using var refusedBackup = await client.PostAsync("/api/settings/backups", null);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refusedBackup.StatusCode);
            using var refusedDiagnostics = await client.PostAsync(
                "/api/settings/diagnostics",
                null);
            Assert.Equal(
                HttpStatusCode.ServiceUnavailable,
                refusedDiagnostics.StatusCode);
            using var refusedQa = await client.PostAsync(
                $"/api/projects/{projectId}/qa/reports",
                null);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refusedQa.StatusCode);
            using var refusedUpload = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("refused.md", "text/markdown", "refused"u8.ToArray()));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refusedUpload.StatusCode);
            using var backupsAfter = JsonDocument.Parse(
                await client.GetStringAsync("/api/settings/backups"));
            Assert.Equal(
                backupCount,
                backupsAfter.RootElement.GetProperty("backups").GetArrayLength());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void Service_lifecycle_events_are_best_effort_and_safe()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var service = new AuditService(store);
        var trail = new AuditTrail(service, data.Path);

        StoryForge.App.Audit.AuditEndpointSupport.RecordServiceLifecycle(
            trail,
            started: true,
            mode: "network");
        StoryForge.App.Audit.AuditEndpointSupport.RecordServiceLifecycle(
            trail,
            started: false,
            mode: "network");
        StoryForge.App.Audit.AuditEndpointSupport.RecordServiceLifecycle(
            null,
            started: true,
            mode: "local");

        var items = store.Query(new AuditQuery()).Items;
        Assert.Equal(2, items.Count);
        foreach (var item in items)
        {
            Assert.Equal("system", item.Category);
            Assert.Equal("system", item.Actor.Type);
            Assert.Equal(AuditService.HostProducer, item.Actor.Id);
            Assert.Equal(AuditService.HostProducer, item.Target?.Id);
            Assert.Equal("network", item.Metadata.GetProperty("mode").GetString());
        }
        Assert.Equal("service.started", items[0].EventType);
        Assert.Equal("service.stopped", items[1].EventType);
        Assert.True(store.VerifyIntegrity().Valid);
    }

    private static (string ProjectId, string ArtifactId) Seed(string data)
    {
        var database = Path.Combine(data, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var project = projects.Create("Audit coverage project", null);
        var artifactId = WorkflowRunStore.FamilyId("artifact-test", "outline");
        RevisionFixture.Seed(
            store,
            project.ProjectId,
            "run_a",
            "outline",
            "{\"title\":\"Secret artifact content\"}");
        return (project.ProjectId, artifactId);
    }

    private static MultipartFormDataContent Form(
        string fileName,
        string contentType,
        byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return form;
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(ui, "index.html"), "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
            DataDirectory = data,
            UiDirectory = ui,
        });
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-audit-coverage-{Guid.NewGuid():N}");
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-audit-lifecycle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
