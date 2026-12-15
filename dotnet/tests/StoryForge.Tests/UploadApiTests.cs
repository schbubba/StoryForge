using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Project upload routes, driven through the real host.</summary>
public sealed class UploadApiTests
{
    [Fact]
    public async Task Host_stores_a_valid_file_and_returns_an_artifact_id()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client);

            using var response = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("brief.md", "text/markdown", "# Brief\n"u8.ToArray()));

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);

            using var document = JsonDocument.Parse(body);
            var artifactId = document.RootElement.GetProperty("artifactId").GetString();
            Assert.NotNull(artifactId);
            Assert.Equal(64, artifactId!.Length);
            Assert.Equal("brief.md", document.RootElement.GetProperty("fileName").GetString());
            Assert.Equal(
                "# Brief\n"u8.Length,
                document.RootElement.GetProperty("sizeBytes").GetInt64());
            Assert.Equal(
                "text/markdown",
                document.RootElement.GetProperty("contentType").GetString());
            Assert.True(File.Exists(Path.Combine(
                data,
                "projects",
                projectId,
                "uploads",
                artifactId + ".md")));

            // The id names a file the client can read back.
            using var stored = await client.GetAsync(
                $"/api/projects/{projectId}/uploads/{artifactId}");
            Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
            Assert.Equal("# Brief\n", await stored.Content.ReadAsStringAsync());

            using var unknown = await client.GetAsync(
                $"/api/projects/{projectId}/uploads/{new string('a', 64)}");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

            // The upload is a project artifact the client can list and open.
            using var list = await client.GetAsync(
                $"/api/projects/{projectId}/artifacts?limit=200&offset=0");
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var listJson = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var family = listJson.RootElement
                .GetProperty("families")
                .EnumerateArray()
                .Single(item => item.GetProperty("artifactId").GetString() == artifactId);
            Assert.Equal("upload", family.GetProperty("artifactType").GetString());
            var version = Assert.Single(family.GetProperty("versions").EnumerateArray());
            Assert.Equal(1, version.GetProperty("version").GetInt32());
            Assert.Equal("brief.md", version.GetProperty("fileName").GetString());
            Assert.Equal(
                "# Brief\n"u8.Length,
                version.GetProperty("byteLength").GetInt64());

            using var detail = await client.GetAsync(
                $"/api/artifacts/{artifactId}/versions/1?projectId={projectId}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var detailJson = JsonDocument.Parse(
                await detail.Content.ReadAsStringAsync());
            Assert.Equal(
                $"/api/projects/{projectId}/uploads/{artifactId}",
                detailJson.RootElement.GetProperty("contentLink").GetString());

            using var content = await client.GetAsync(
                $"/api/artifacts/{artifactId}/versions/1/content?projectId={projectId}");
            Assert.Equal(HttpStatusCode.OK, content.StatusCode);
            Assert.Equal("# Brief\n", await content.Content.ReadAsStringAsync());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Concurrent_uploads_of_the_same_bytes_both_succeed()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client);
            var bytes = "# Same\n"u8.ToArray();

            var responses = await Task.WhenAll(
                client.PostAsync(
                    $"/api/projects/{projectId}/uploads",
                    Form("brief.md", "text/markdown", bytes)),
                client.PostAsync(
                    $"/api/projects/{projectId}/uploads",
                    Form("brief.md", "text/markdown", bytes)));
            using var first = responses[0];
            using var second = responses[1];
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            using var firstBody = JsonDocument.Parse(
                await first.Content.ReadAsStringAsync());
            using var secondBody = JsonDocument.Parse(
                await second.Content.ReadAsStringAsync());
            Assert.Equal(
                firstBody.RootElement.GetProperty("artifactId").GetString(),
                secondBody.RootElement.GetProperty("artifactId").GetString());
            Assert.Empty(Directory.GetFiles(data, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_and_accepts_the_default_25_MiB_upload_limit()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            using var settings = JsonDocument.Parse(
                await client.GetStringAsync("/api/settings"));
            Assert.Equal(
                25 * 1024 * 1024,
                settings.RootElement.GetProperty("maxUploadBytes").GetInt32());
            var projectId = await CreateProjectAsync(client);
            var bytes = new byte[25 * 1024 * 1024];
            Array.Fill(bytes, (byte)'a');

            using var response = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("large.txt", "text/plain", bytes));

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_enforces_the_saved_max_upload_bytes_limit()
    {
        var data = TemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(data, "host-settings.json"),
                """
                {
                  "version": 1,
                  "securityMode": "local",
                  "host": "127.0.0.1",
                  "port": 0,
                  "maxJsonBodyBytes": 1048576,
                  "maxUploadBytes": 4194304
                }
                """);

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            using var settings = JsonDocument.Parse(
                await client.GetStringAsync("/api/settings"));
            Assert.Equal(
                4194304,
                settings.RootElement.GetProperty("maxUploadBytes").GetInt32());
            var projectId = await CreateProjectAsync(client);
            var bytes = new byte[5 * 1024 * 1024];
            Array.Fill(bytes, (byte)'a');

            using var response = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("big.txt", "text/plain", bytes));

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Contains(
                "4 MiB",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_a_file_over_25_MiB()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client);

            var bytes = new byte[(25 * 1024 * 1024) + 1];
            using var response = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("big.txt", "text/plain", bytes));

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Contains(
                "25 MiB",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_a_wrong_type()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client);

            using var refusedExtension = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("tool.exe", "application/octet-stream", [0x4D, 0x5A]));
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, refusedExtension.StatusCode);

            using var refusedType = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("cover.png", "text/plain", "not an image"u8.ToArray()));
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, refusedType.StatusCode);

            using var refusedContent = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("cover.png", "image/png", "not an image"u8.ToArray()));
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, refusedContent.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_does_not_turn_a_path_like_name_into_a_path()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client);

            using var response = await client.PostAsync(
                $"/api/projects/{projectId}/uploads",
                Form("../../evil.md", "text/markdown", "hello\n"u8.ToArray()));

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());
            Assert.Equal(
                "evil.md",
                document.RootElement.GetProperty("fileName").GetString());
            Assert.False(File.Exists(Path.Combine(data, "evil.md")));
            Assert.False(File.Exists(Path.Combine(data, "..", "evil.md")));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_answers_404_for_an_unknown_project()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync(
                "/api/projects/missing/uploads",
                Form("brief.md", "text/markdown", "# Brief\n"u8.ToArray()));

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> CreateProjectAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/projects",
            new { name = "Uploads" });
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("projectId").GetString()
            ?? throw new InvalidOperationException("The project id was absent.");
    }

    private static MultipartFormDataContent Form(
        string fileName,
        string contentType,
        byte[] bytes)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);
        return content;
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
            $"storyforge-uploads-{Guid.NewGuid():N}");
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
