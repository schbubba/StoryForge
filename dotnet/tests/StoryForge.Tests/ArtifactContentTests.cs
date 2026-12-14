using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace StoryForge.Tests;

/// <summary>Content and diff routes refuse an unreadable file and report a missing one.</summary>
public sealed class ArtifactContentTests
{
    [Fact]
    public async Task Host_reports_an_unreadable_content_file_as_a_server_error()
    {
        await using var host = await RevisionHost.StartAsync();
        using var locked = Lock(host, host.Outline, 1);

        using var response = await host.Client.GetAsync(
            ContentPath(host, host.Outline, 1));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertUnreadable(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Host_reports_an_unreadable_diff_file_as_a_server_error()
    {
        await using var host = await RevisionHost.StartAsync();
        await CreateRevisionAsync(host);
        using var locked = Lock(host, host.Outline, 2);

        using var response = await host.Client.GetAsync(DiffPath(host, 2));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertUnreadable(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Host_reports_an_unreadable_diff_parent_file_as_a_server_error()
    {
        await using var host = await RevisionHost.StartAsync();
        await CreateRevisionAsync(host);
        using var locked = Lock(host, host.Outline, 1);

        using var response = await host.Client.GetAsync(DiffPath(host, 2));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertUnreadable(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Host_reports_a_missing_content_file_as_not_found()
    {
        await using var host = await RevisionHost.StartAsync();
        // The file is gone before the request, the same state as a delete
        // that races the read; both must answer 404, not 500.
        File.Delete(host.ContentPath(host.Outline, 1));

        using var content = await host.Client.GetAsync(
            ContentPath(host, host.Outline, 1));
        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
    }

    [Fact]
    public async Task Host_reports_either_missing_diff_file_as_not_found()
    {
        await using var host = await RevisionHost.StartAsync();
        await CreateRevisionAsync(host);

        File.Delete(host.ContentPath(host.Outline, 2));
        using var childMissing = await host.Client.GetAsync(DiffPath(host, 2));
        Assert.Equal(HttpStatusCode.NotFound, childMissing.StatusCode);

        File.Delete(host.ContentPath(host.Outline, 1));
        using var parentMissing = await host.Client.GetAsync(DiffPath(host, 2));
        Assert.Equal(HttpStatusCode.NotFound, parentMissing.StatusCode);
    }

    private static string ContentPath(RevisionHost host, string artifactId, int version) =>
        $"/api/artifacts/{artifactId}/versions/{version}/content"
        + $"?projectId={host.Project.ProjectId}";

    private static string DiffPath(RevisionHost host, int version) =>
        $"/api/artifacts/{host.Outline}/versions/{version}/diff"
        + $"?projectId={host.Project.ProjectId}";

    private static FileStream Lock(RevisionHost host, string artifactId, int version) =>
        new(
            host.ContentPath(artifactId, version),
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);

    private static void AssertUnreadable(string body)
    {
        using var document = JsonDocument.Parse(body);
        Assert.Contains(
            "could not be read",
            document.RootElement.GetProperty("error").GetString(),
            StringComparison.Ordinal);
    }

    private static async Task CreateRevisionAsync(RevisionHost host)
    {
        host.Runtime.Mode = RevisionRuntimeMode.JsonReply;
        using var created = await host.Client.PostAsJsonAsync(
            $"/api/artifacts/{host.Outline}/versions/1/revisions"
            + $"?projectId={host.Project.ProjectId}",
            new { instruction = "Use B.", actor = "tester" });
        created.EnsureSuccessStatusCode();
    }
}
