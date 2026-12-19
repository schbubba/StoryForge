using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Exports;
using StoryForge.App.Web.Uploads;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.Tests;

/// <summary>Project export routes, driven through the real host.</summary>
public sealed class ExportApiTests
{
    [Fact]
    public async Task Host_exports_approved_artifacts_and_serves_the_file()
    {
        var data = TemporaryDirectory();
        try
        {
            var (store, _, project) = Seed(data);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                "{\"title\":\"A\"}");
            store.RecordArtifactDecision(
                project.ProjectId,
                WorkflowRunStore.FamilyId("artifact-test", "outline"),
                1,
                "approved",
                null,
                "tester");

            var secrets = Path.Combine(data, "secrets");
            Directory.CreateDirectory(secrets);
            File.WriteAllText(Path.Combine(secrets, "vault.json"), "VAULT-JSON-MARKER");
            File.WriteAllText(Path.Combine(secrets, "vault.key"), "VAULT-KEY-MARKER");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/exports",
                null);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadAsStringAsync();
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);

            using var dto = JsonDocument.Parse(body);
            var exportId = dto.RootElement.GetProperty("exportId").GetString();
            Assert.NotNull(exportId);
            Assert.StartsWith("export-", exportId, StringComparison.Ordinal);
            Assert.Equal(
                $"/api/exports/{exportId}",
                dto.RootElement.GetProperty("downloadUrl").GetString());
            Assert.True(dto.RootElement.GetProperty("sizeBytes").GetInt64() > 0);
            Assert.True(File.Exists(Path.Combine(data, "exports", exportId + ".md")));

            using var download = await client.GetAsync($"/api/exports/{exportId}");
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(
                "text/markdown",
                download.Content.Headers.ContentType?.MediaType);
            var text = await download.Content.ReadAsStringAsync();
            Assert.Contains("Export test", text, StringComparison.Ordinal);
            Assert.Contains("{\"title\":\"A\"}", text, StringComparison.Ordinal);
            Assert.DoesNotContain(data, text, StringComparison.Ordinal);
            Assert.DoesNotContain("VAULT-JSON-MARKER", text, StringComparison.Ordinal);
            Assert.DoesNotContain("VAULT-KEY-MARKER", text, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_exports_an_uploaded_file()
    {
        var data = TemporaryDirectory();
        try
        {
            var (store, _, project) = Seed(data);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                "{\"title\":\"A\"}");
            store.RecordArtifactDecision(
                project.ProjectId,
                WorkflowRunStore.FamilyId("artifact-test", "outline"),
                1,
                "approved",
                null,
                "tester");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var upload = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/uploads",
                Form("brief.md", "text/markdown", "# Brief\n"u8.ToArray()));
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);

            using var created = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/exports",
                null);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var dto = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var exportId = dto.RootElement.GetProperty("exportId").GetString();

            using var download = await client.GetAsync($"/api/exports/{exportId}");
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            var text = await download.Content.ReadAsStringAsync();
            Assert.Contains("## Uploaded files", text, StringComparison.Ordinal);
            Assert.Contains("### brief.md", text, StringComparison.Ordinal);
            Assert.Contains("# Brief", text, StringComparison.Ordinal);
            Assert.DoesNotContain(data, text, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_does_not_serve_another_users_export()
    {
        var data = TemporaryDirectory();
        try
        {
            var (store, projects, project) = Seed(data);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                "{\"title\":\"A\"}");
            store.RecordArtifactDecision(
                project.ProjectId,
                WorkflowRunStore.FamilyId("artifact-test", "outline"),
                1,
                "approved",
                null,
                "tester");
            using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE projects SET owner_user_id = 'user_other', organization_id = 'org_other' WHERE project_id = $id;";
                command.Parameters.AddWithValue("$id", project.ProjectId);
                command.ExecuteNonQuery();
            }

            var exports = new ExportService(
                projects,
                new ArtifactApi(store, projects),
                new QaStore(store.DatabasePath),
                new ProjectUploadStore(store.DatabasePath),
                data);
            var export = exports.Create(project.ProjectId);
            Assert.NotNull(export);

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            using var download = await client.GetAsync($"/api/exports/{export!.ExportId}");
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_an_export_while_the_review_gate_is_open()
    {
        var data = TemporaryDirectory();
        try
        {
            var (store, _, project) = Seed(data);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                "{\"title\":\"A\"}");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/exports",
                null);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("review gate", body, StringComparison.Ordinal);
            Assert.Contains(
                WorkflowRunStore.FamilyId("artifact-test", "outline"),
                body,
                StringComparison.Ordinal);
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_an_export_with_no_approved_artifact()
    {
        var data = TemporaryDirectory();
        try
        {
            var (_, _, project) = Seed(data);

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/exports",
                null);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains(
                "no approved artifact",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_answers_404_for_unknown_projects_and_exports()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var missingProject = await client.PostAsync(
                "/api/projects/missing/exports",
                null);
            Assert.Equal(HttpStatusCode.NotFound, missingProject.StatusCode);

            using var missingExport = await client.GetAsync(
                "/api/exports/export-20260101T000000Z-00000000");
            Assert.Equal(HttpStatusCode.NotFound, missingExport.StatusCode);

            using var traversal = await client.GetAsync(
                "/api/exports/..%2F..%2Fapp.db");
            Assert.Equal(HttpStatusCode.NotFound, traversal.StatusCode);
        }
        finally
        {
            Delete(data);
        }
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

    private static (WorkflowRunStore Store, ProjectStore Projects, ProjectRecord Project) Seed(
        string data)
    {
        var database = Path.Combine(data, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var project = projects.Create("Export test", null);
        return (store, projects, project);
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        // Serve a UI build, as the shipped host does, so an unmatched API path
        // takes the same fallback route here as in production.
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(ui, "index.html"), "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
            DataDirectory = data,
            UiDirectory = ui,
        });
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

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
            $"storyforge-export-{Guid.NewGuid():N}");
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
