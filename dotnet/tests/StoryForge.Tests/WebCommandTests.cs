using System.Net;
using System.Net.Http.Json;
using StoryForge.App.Web;

namespace StoryForge.Tests;

public sealed class WebCommandTests : IDisposable
{
    private readonly string _data =
        Directory.CreateTempSubdirectory("storyforge-web-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_data, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Rejects_a_foreign_host_header()
    {
        await using var server = await StartAsync();
        using var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/workflows");
        request.Headers.Host = "attacker.example";

        var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == HttpStatusCode.Forbidden,
            $"Foreign Host was not rejected. Host={request.Headers.Host}; "
            + $"server={server.BaseAddress}; mode={server.Mode}; "
            + $"status={(int)response.StatusCode}; body={body}");
        Assert.Contains("Host", body, StringComparison.Ordinal);

        using var ipv6 = new HttpRequestMessage(HttpMethod.Get, "/api/workflows");
        ipv6.Headers.Host = $"[::1]:{server.BaseAddress.Port}";
        var ipv6Response = await client.SendAsync(ipv6);
        var ipv6Body = await ipv6Response.Content.ReadAsStringAsync();
        Assert.True(
            ipv6Response.StatusCode == HttpStatusCode.OK,
            $"Loopback IPv6 Host was rejected. Host={ipv6.Headers.Host}; "
            + $"server={server.BaseAddress}; mode={server.Mode}; "
            + $"status={(int)ipv6Response.StatusCode}; body={ipv6Body}");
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

    [Fact]
    public async Task Serves_the_ui_build_and_falls_back_to_index()
    {
        var ui = Directory.CreateTempSubdirectory("storyforge-ui-");
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(ui.FullName, "index.html"),
                "<!doctype html><title>StoryForge</title>");
            Directory.CreateDirectory(Path.Combine(ui.FullName, "assets"));
            await File.WriteAllTextAsync(
                Path.Combine(ui.FullName, "assets", "app.js"),
                "console.log('ui');");

            await using var server = await StartAsync(ui.FullName);
            using var client = server.CreateClient();

            var root = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, root.StatusCode);
            Assert.Contains(
                "StoryForge",
                await root.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var asset = await client.GetAsync("/assets/app.js");
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
            Assert.Contains(
                "console.log",
                await asset.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var route = await client.GetAsync("/runs/run_123");
            Assert.Equal(HttpStatusCode.OK, route.StatusCode);
            Assert.Contains(
                "StoryForge",
                await route.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var api = await client.GetAsync("/api/workflows");
            Assert.Equal(HttpStatusCode.OK, api.StatusCode);
            Assert.Equal(
                "application/json",
                api.Content.Headers.ContentType?.MediaType);

            var missing = await client.GetAsync("/api/does-not-exist");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            using var post = new HttpRequestMessage(HttpMethod.Post, "/runs/run_123");
            Assert.Equal(
                HttpStatusCode.MethodNotAllowed,
                (await client.SendAsync(post)).StatusCode);

            using var unknownApi =
                new HttpRequestMessage(HttpMethod.Post, "/api/does-not-exist");
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await client.SendAsync(unknownApi)).StatusCode);

            using var foreign = new HttpRequestMessage(HttpMethod.Get, "/");
            foreign.Headers.Host = "attacker.example";
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await client.SendAsync(foreign)).StatusCode);
        }
        finally
        {
            ui.Delete(true);
        }
    }

    [Fact]
    public async Task Run_returns_when_the_token_is_cancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var run = new WebCommand().RunAsync(
            new WebCommandOptions
            {
                Port = 0,
                WorkflowsDirectory = WorkflowsDirectory(),
                UiDirectory = "missing-ui",
            },
            TextWriter.Null,
            cancellation.Token);

        await Task.Delay(TimeSpan.FromMilliseconds(250));
        cancellation.Cancel();

        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(run, finished);
        Assert.Equal(0, await run);
    }

    [Fact]
    public void Parses_the_ui_directory()
    {
        var options = WebCommandOptions.Parse(["--ui", "dist"]);

        Assert.Equal("dist", options.UiDirectory);
    }

    [Fact]
    public void Parses_the_certificate_password_file()
    {
        var options = WebCommandOptions.Parse(["--cert-password-file", "secret"]);

        Assert.Equal("secret", options.CertificatePasswordFile);
    }

    [Fact]
    public void Refuses_a_certificate_password_on_the_command_line() =>
        Assert.Throws<ArgumentException>(
            () => WebCommandOptions.Parse(["--cert-password", "secret"]));

    [Fact]
    public void Parses_the_owner_reset_flag()
    {
        var options = WebCommandOptions.Parse(["--reset-owner"]);

        Assert.True(options.ResetOwner);
    }

    [Fact]
    public void Reports_the_attempted_ui_path_when_no_build_is_present() =>
        Assert.Equal(
            $"none ({Path.GetFullPath("missing-ui")})",
            UiHosting.Describe(null, "missing-ui"));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("192.168.1.10", false)]
    public void Only_loopback_hosts_are_accepted(string host, bool expected) =>
        Assert.Equal(expected, WebCommand.IsLoopback(host));

    private Task<WebServerHandle> StartAsync(string? uiDirectory = null) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
            UiDirectory = uiDirectory ?? "ui/dist",
            DataDirectory = _data,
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
