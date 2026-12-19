using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace StoryForge.Tests;

public enum RevisionRuntimeMode
{
    JsonReply,
    ProseReply,
    TextReply,
    NoTextReply,
    Hang,
}

internal sealed class RevisionRuntimeModeHolder
{
    public RevisionRuntimeMode Mode { get; set; }

    public System.Text.Json.Nodes.JsonNode? LastRequest { get; set; }

    /// <summary>The text a <see cref="RevisionRuntimeMode.TextReply"/> sends back.</summary>
    public string? ReplyText { get; set; }
}

/// <summary>A local stand-in for the Python step runtime.</summary>
internal sealed class RevisionRuntime : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly RevisionRuntimeModeHolder _mode;

    private RevisionRuntime(
        WebApplication app,
        Uri baseAddress,
        RevisionRuntimeModeHolder mode)
    {
        _app = app;
        BaseAddress = baseAddress;
        _mode = mode;
    }

    public Uri BaseAddress { get; }

    public RevisionRuntimeMode Mode
    {
        get => _mode.Mode;
        set => _mode.Mode = value;
    }

    public System.Text.Json.Nodes.JsonNode? LastRequest => _mode.LastRequest;

    public string? ReplyText
    {
        get => _mode.ReplyText;
        set => _mode.ReplyText = value;
    }

    public static async Task<RevisionRuntime> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var mode = new RevisionRuntimeModeHolder();
        app.MapGet(
            "/v1/health",
            () => Results.Text(
                RuntimeStubServer.HealthyHealth,
                "application/json"));
        app.MapPost(
            "/v1/workflow/steps/execute",
            async (HttpContext context) =>
            {
                using (var reader = new StreamReader(context.Request.Body))
                {
                    mode.LastRequest = System.Text.Json.Nodes.JsonNode.Parse(
                        await reader.ReadToEndAsync());
                }

                switch (mode.Mode)
                {
                    case RevisionRuntimeMode.Hang:
                        try
                        {
                            await Task.Delay(
                                TimeSpan.FromSeconds(30),
                                context.RequestAborted);
                        }
                        catch (OperationCanceledException)
                        {
                            return Results.Empty;
                        }

                        return Results.Json(new { status = "failed" });
                    case RevisionRuntimeMode.ProseReply:
                        return Results.Json(new
                        {
                            status = "succeeded",
                            outputs = new { text = "Here is a new title." },
                        });
                    case RevisionRuntimeMode.TextReply:
                        return Results.Json(new
                        {
                            status = "succeeded",
                            outputs = new { text = mode.ReplyText },
                        });
                    case RevisionRuntimeMode.NoTextReply:
                        return Results.Json(new
                        {
                            status = "succeeded",
                            outputs = new { },
                        });
                    default:
                        return Results.Json(new
                        {
                            status = "succeeded",
                            outputs = new { text = "{\"title\":\"B\"}" },
                        });
                }
            });
        await app.StartAsync();
        return new RevisionRuntime(app, new Uri(app.Urls.First()), mode);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
