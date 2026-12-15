using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Project ETag and If-Match over the real host.</summary>
public sealed class ProjectEtagApiTests
{
    [Fact]
    public async Task A_stale_project_edit_returns_412()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateAsync(client);

            using var read = await client.GetAsync($"/api/projects/{projectId}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var etag = Assert.Single(read.Headers.GetValues("ETag"));

            using var first = await PatchAsync(client, projectId, "Two", etag);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var next = Assert.Single(first.Headers.GetValues("ETag"));
            Assert.NotEqual(etag, next);

            using var stale = await PatchAsync(client, projectId, "Three", etag);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

            // A client that sends no If-Match keeps working.
            using var noHeader = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}",
                new { name = "Four" });
            Assert.Equal(HttpStatusCode.OK, noHeader.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task A_stale_archive_returns_412()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateAsync(client);

            using var read = await client.GetAsync($"/api/projects/{projectId}");
            var etag = Assert.Single(read.Headers.GetValues("ETag"));

            using var changed = await PatchAsync(client, projectId, "Two", etag);
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

            using var stale = await PostAsync(
                client,
                $"/api/projects/{projectId}/archive",
                etag);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

            var current = Assert.Single(changed.Headers.GetValues("ETag"));
            using var archived = await PostAsync(
                client,
                $"/api/projects/{projectId}/archive",
                current);
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Concurrent_patches_with_the_same_etag_have_one_winner()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateAsync(client);

            for (var round = 0; round < 5; round++)
            {
                using var read = await client.GetAsync($"/api/projects/{projectId}");
                Assert.Equal(HttpStatusCode.OK, read.StatusCode);
                var etag = Assert.Single(read.Headers.GetValues("ETag"));

                var left = $"Left{round}";
                var right = $"Right{round}";
                var responses = await Task.WhenAll(
                    PatchAsync(client, projectId, left, etag),
                    PatchAsync(client, projectId, right, etag));
                using var first = responses[0];
                using var second = responses[1];

                var accepted = responses
                    .Where(response => response.StatusCode == HttpStatusCode.OK)
                    .ToArray();
                var refused = responses
                    .Where(response => response.StatusCode == HttpStatusCode.PreconditionFailed)
                    .ToArray();
                Assert.Single(accepted);
                Assert.Single(refused);

                using var winner = JsonDocument.Parse(
                    await accepted[0].Content.ReadAsStringAsync());
                var winnerName = winner.RootElement.GetProperty("name").GetString();
                using var final = await client.GetAsync($"/api/projects/{projectId}");
                Assert.Equal(HttpStatusCode.OK, final.StatusCode);
                using var finalProject = JsonDocument.Parse(
                    await final.Content.ReadAsStringAsync());
                Assert.Equal(
                    winnerName,
                    finalProject.RootElement.GetProperty("name").GetString());
                Assert.Equal(
                    Assert.Single(accepted[0].Headers.GetValues("ETag")),
                    Assert.Single(final.Headers.GetValues("ETag")));
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Concurrent_patch_and_archive_with_the_same_etag_have_one_winner()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateAsync(client);
            using var read = await client.GetAsync($"/api/projects/{projectId}");
            var etag = Assert.Single(read.Headers.GetValues("ETag"));

            var responses = await Task.WhenAll(
                PatchAsync(client, projectId, "Changed", etag),
                PostAsync(client, $"/api/projects/{projectId}/archive", etag));
            using var first = responses[0];
            using var second = responses[1];

            Assert.Single(responses, response =>
                response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response =>
                response.StatusCode == HttpStatusCode.PreconditionFailed);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Concurrent_restores_with_the_same_etag_have_one_winner()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateAsync(client);
            using var read = await client.GetAsync($"/api/projects/{projectId}");
            var activeEtag = Assert.Single(read.Headers.GetValues("ETag"));
            using var archived = await PostAsync(
                client,
                $"/api/projects/{projectId}/archive",
                activeEtag);
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
            var archivedEtag = Assert.Single(archived.Headers.GetValues("ETag"));

            var responses = await Task.WhenAll(
                PostAsync(client, $"/api/projects/{projectId}/restore", archivedEtag),
                PostAsync(client, $"/api/projects/{projectId}/restore", archivedEtag));
            var accepted = Assert.Single(
                responses,
                response => response.StatusCode == HttpStatusCode.OK);
            var refused = Assert.Single(
                responses,
                response => response.StatusCode == HttpStatusCode.PreconditionFailed);
            using var acceptedScope = accepted;
            using var refusedScope = refused;

            using var final = await client.GetAsync($"/api/projects/{projectId}");
            using var finalProject = JsonDocument.Parse(
                await final.Content.ReadAsStringAsync());
            Assert.Equal("active", finalProject.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                Assert.Single(accepted.Headers.GetValues("ETag")),
                Assert.Single(final.Headers.GetValues("ETag")));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task A_location_change_makes_an_old_etag_stale()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateAsync(client);
            using var read = await client.GetAsync($"/api/projects/{projectId}");
            var etag = Assert.Single(read.Headers.GetValues("ETag"));

            using var location = await client.PostAsJsonAsync(
                $"/api/projects/{projectId}/locations",
                new { name = "Radio room" });
            Assert.Equal(HttpStatusCode.Created, location.StatusCode);

            using var stale = await PatchAsync(client, projectId, "Changed", etag);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

            using var final = await client.GetAsync($"/api/projects/{projectId}");
            Assert.NotEqual(etag, Assert.Single(final.Headers.GetValues("ETag")));
            using var finalProject = JsonDocument.Parse(
                await final.Content.ReadAsStringAsync());
            Assert.Equal("One", finalProject.RootElement.GetProperty("name").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> CreateAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/projects", new { name = "One" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var document = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("projectId").GetString()
            ?? throw new InvalidOperationException("The project id was absent.");
    }

    private static async Task<HttpResponseMessage> PatchAsync(
        HttpClient client,
        string projectId,
        string name,
        string etag)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/projects/{projectId}")
        {
            Content = JsonContent.Create(new { name }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string path,
        string etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await client.SendAsync(request);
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
            $"storyforge-etag-{Guid.NewGuid():N}");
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
