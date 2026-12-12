using System.Net;
using System.Net.Http.Json;
using StoryForge.App.Web;

namespace StoryForge.Tests;

public sealed class WebCommandTests
{
    [Fact]
    public async Task Rejects_a_foreign_host_header()
    {
        await using var server = await StartAsync();
        using var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/workflows");
        request.Headers.Host = "attacker.example";

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(
            "Host",
            await response.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        using var ipv6 = new HttpRequestMessage(HttpMethod.Get, "/api/workflows");
        ipv6.Headers.Host = $"[::1]:{server.BaseAddress.Port}";
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.SendAsync(ipv6)).StatusCode);
    }

    [Fact]
    public async Task Rejects_a_cross_origin_post_and_allows_the_server_origin()
    {
        await using var server = await StartAsync();
        using var client = server.CreateClient();
        const string validate = "/api/workflows/validate";

        using var foreign = new HttpRequestMessage(HttpMethod.Post, validate)
        {
            Content = JsonContent.Create(new { path = "short-drama-episode" }),
        };
        foreign.Headers.Add("Origin", "http://attacker.example");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.SendAsync(foreign)).StatusCode);

        using var same = new HttpRequestMessage(HttpMethod.Post, validate)
        {
            Content = JsonContent.Create(new { path = "short-drama-episode" }),
        };
        same.Headers.Add("Origin", server.BaseAddress.ToString().TrimEnd('/'));
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.SendAsync(same)).StatusCode);
    }

    [Fact]
    public async Task Refuses_a_non_loopback_bind()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => new WebCommand().StartAsync(
                new WebCommandOptions { Host = "0.0.0.0", Port = 0 }));
    }

    [Fact]
    public async Task Serves_the_workflow_api_without_a_review_page()
    {
        await using var server = await StartAsync();
        using var client = server.CreateClient();

        var list = await client.GetAsync("/api/workflows");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("192.168.1.10", false)]
    public void Only_loopback_hosts_are_accepted(string host, bool expected) =>
        Assert.Equal(expected, WebCommand.IsLoopback(host));

    private static Task<WebServerHandle> StartAsync() =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
        });

    private static string WorkflowsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            "workflows");
    }
}
