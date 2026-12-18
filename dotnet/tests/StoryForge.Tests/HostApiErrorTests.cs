using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Diagnostics;
using StoryForge.App.Web.SystemApi;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>RFC 9457 host API faults and additive error trace ids.</summary>
public sealed class HostApiErrorTests
{
    [Fact]
    public async Task Unhandled_api_exception_returns_problem_details_and_one_owned_occurrence()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        SystemEndpoints.UseRequestId(app);
        DiagnosticApiMiddleware.UseHostDiagnostics(app, store);
        app.MapGet(
            "/api/boom",
            (HttpContext _) =>
            {
                throw new InvalidOperationException(
                    "failed with Authorization: Bearer secret-boom-123");
            });
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/boom");
        request.Headers.Add("X-Request-Id", "trace-boom-001");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(
            "application/problem+json",
            response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            "trace-boom-001",
            Assert.Single(response.Headers.GetValues("X-Request-Id")));
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-boom-123", raw, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        Assert.Equal("host.unhandled-exception", root.GetProperty("code").GetString());
        Assert.Equal("trace-boom-001", root.GetProperty("traceId").GetString());
        Assert.Equal(500, root.GetProperty("status").GetInt32());
        Assert.StartsWith(
            "https://storyforge.local/problems/",
            root.GetProperty("type").GetString(),
            StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("detail").GetString()));

        var page = store.QueryDiagnosticOccurrences(new DiagnosticOccurrenceQuery
        {
            Limit = 10,
        });
        var occurrence = Assert.Single(page.Items);
        Assert.Equal("host.unhandled-exception", occurrence.Code);
        Assert.Equal(DiagnosticSeverity.Error, occurrence.Severity);
        Assert.Equal(DiagnosticSourceBoundary.HostApi, occurrence.SourceBoundary);
        Assert.Equal("trace-boom-001", occurrence.TraceId);
        Assert.Equal("trace-boom-001", occurrence.RequestId);
        Assert.Equal("InvalidOperationException", occurrence.ExceptionType);
        Assert.DoesNotContain("secret-boom-123", occurrence.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Existing_error_envelopes_gain_the_request_trace_id_without_losing_fields()
    {
        using var data = new TempDirectory();
        await using var server = await StartAsync(data.Path);
        using var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs/run_missing");
        request.Headers.Add("X-Request-Id", "trace-404-001");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.True(root.TryGetProperty("error", out var error));
        Assert.Contains("run_missing", error.GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("diagnostics").ValueKind);
        Assert.True(root.TryGetProperty("code", out _));
        Assert.Equal("trace-404-001", root.GetProperty("traceId").GetString());
        Assert.Equal(
            "trace-404-001",
            Assert.Single(response.Headers.GetValues("X-Request-Id")));
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        await File.WriteAllTextAsync(
            Path.Combine(ui, "index.html"),
            "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
            DataDirectory = data,
            UiDirectory = ui,
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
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
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-api-error-" + Guid.NewGuid().ToString("N"));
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
