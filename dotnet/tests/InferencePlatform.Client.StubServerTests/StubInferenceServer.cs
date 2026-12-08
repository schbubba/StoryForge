using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InferencePlatform.Client.StubServerTests;

internal sealed record RecordedRequest(string Method, string Path, string Accept, string Body);

/// <summary>
/// A real HTTP server on loopback that answers the published contract with fixed
/// responses. The C# client is exercised over sockets, so routing, headers, JSON
/// and chunked SSE are all real, without a Python service, an engine or a model.
/// </summary>
internal sealed class StubInferenceServer : IAsyncDisposable
{
    private const string ProviderJson =
        """
        {
          "providers": [
            {
              "provider_id": "stub",
              "display_name": "Stub Provider",
              "version": "1.0.0-stub",
              "transport": "in-process",
              "status": "available",
              "capabilities": {
                "values": ["chat", "streaming", "text_generation"],
                "discovers_models": true,
                "reports_hardware": false,
                "manages_model_lifecycle": false,
                "max_concurrency": 1,
                "notes": []
              },
              "health": {
                "status": "healthy",
                "message": "ready",
                "checked_at": "2026-01-01T00:00:00+00:00",
                "details": {}
              }
            }
          ]
        }
        """;

    private const string ModelsJson =
        """
        {
          "models": [
            {
              "model_id": "stub-7b",
              "provider_id": "stub",
              "qualified_id": "stub:stub-7b",
              "display_name": "Stub 7B",
              "state": "loaded",
              "context_window": 8192,
              "max_output_tokens": 128,
              "size_bytes": 17000000000,
              "capabilities": {
                "values": ["chat", "streaming", "text_generation"],
                "input_modalities": ["text"],
                "output_modalities": ["text"],
                "notes": []
              }
            }
          ],
          "count": 1
        }
        """;

    private const string CapabilitiesJson =
        """
        {
          "capabilities": ["chat", "streaming", "text_generation"],
          "providers": [
            {
              "provider_id": "stub",
              "capabilities": { "values": ["chat", "streaming"], "max_concurrency": 1 },
              "model_count": 1
            }
          ],
          "models": [
            {
              "provider_id": "stub",
              "model_id": "stub-7b",
              "capabilities": { "values": ["chat", "streaming"] }
            }
          ]
        }
        """;

    private const string HealthJson =
        """
        {
          "status": "healthy",
          "service": "stub-inference",
          "version": "0.0.0-stub",
          "contract_version": "1.0.0",
          "providers": [],
          "details": { "provider_count": 1 }
        }
        """;

    private const string InferenceJson =
        """
        {
          "request_id": "req_stub",
          "provider_id": "stub",
          "model_id": "stub-7b",
          "output": { "text": "stubbed reply" },
          "finish_reason": "stop",
          "usage": { "prompt_tokens": 2, "completion_tokens": 2, "total_tokens": 4 }
        }
        """;

    private const string NotFoundJson =
        """{ "error": { "code": "model_not_found", "message": "Model not found", "details": { "searched": ["stub"] } } }""";

    private const string MetadataFrame =
        """{"type":"metadata","request_id":"req_stub","provider_id":"stub","model_id":"stub-7b","index":0,"metadata":{"engine":"stub-engine","route":"direct"},"contract_version":"1.0.0","created_at":"2026-01-01T00:00:00+00:00"}""";

    private readonly WebApplication _app;
    private readonly List<RecordedRequest> _requests = new();
    private readonly TaskCompletionSource _releaseStream =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _streamFinished =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _releaseStalledError =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private StubInferenceServer(WebApplication app) => _app = app;

    public Uri BaseAddress { get; private set; } = null!;

    /// <summary>True once the streaming response has written its terminal frame.</summary>
    public bool StreamFinished => _streamFinished.Task.IsCompleted;

    /// <summary>Send a 500 for the stream and stall its error body.</summary>
    public bool StallErrorBody { get; set; }

    public void ReleaseStalledError() => _releaseStalledError.TrySetResult();

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToList();
            }
        }
    }

    public static async Task<StubInferenceServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // Port 0 asks the OS for a free loopback port, so parallel test classes
        // never collide and CI never depends on a fixed port being free.
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        var server = new StubInferenceServer(app);
        app.Run(server.HandleAsync);

        await app.StartAsync();

        // The bound port is only known after the server has opened its socket.
        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses;
        server.BaseAddress = new Uri(addresses.Single());

        return server;
    }

    /// <summary>Lets the streaming response continue past its first frames.</summary>
    public void ReleaseStream() => _releaseStream.TrySetResult();

    public async ValueTask DisposeAsync()
    {
        _releaseStream.TrySetResult();
        try
        {
            await _app.StopAsync();
        }
        catch (Exception)
        {
            // Shutdown races are expected; nothing to report.
        }

        await _app.DisposeAsync();
    }

    private async Task HandleAsync(HttpContext context)
    {
        try
        {
            var request = context.Request;
            var body = string.Empty;
            if (request.ContentLength is > 0 || request.Headers.TransferEncoding.Count > 0)
            {
                using var reader = new StreamReader(request.Body, Encoding.UTF8);
                body = await reader.ReadToEndAsync();
            }

            var path = request.Path.Value ?? "/";
            lock (_requests)
            {
                _requests.Add(new RecordedRequest(
                    request.Method, path, request.Headers.Accept.ToString(), body));
            }

            if (path.StartsWith("/redirect", StringComparison.Ordinal))
            {
                context.Response.StatusCode = (int)HttpStatusCode.TemporaryRedirect;
                context.Response.Headers.Location = "/v1/health";
                return;
            }

            if (request.Method == "POST" && path == "/v1/inference")
            {
                await WriteJsonAsync(context, HttpStatusCode.OK, InferenceJson);
                return;
            }

            if (request.Method == "POST" && path == "/v1/inference/stream")
            {
                if (StallErrorBody)
                {
                    await WriteStalledErrorAsync(context);
                    return;
                }

                await WriteStreamAsync(context);
                return;
            }

            if (request.Method == "GET")
            {
                switch (path)
                {
                    case "/v1/health":
                        await WriteJsonAsync(context, HttpStatusCode.OK, HealthJson);
                        return;
                    case "/v1/providers":
                        await WriteJsonAsync(context, HttpStatusCode.OK, ProviderJson);
                        return;
                    case "/v1/models":
                        await WriteJsonAsync(context, HttpStatusCode.OK, ModelsJson);
                        return;
                    case "/v1/capabilities":
                        await WriteJsonAsync(context, HttpStatusCode.OK, CapabilitiesJson);
                        return;
                }
            }

            await WriteJsonAsync(context, HttpStatusCode.NotFound, NotFoundJson);
        }
        catch (Exception)
        {
            // The client may abort a stream or the server may be shutting down.
            context.Abort();
        }
    }

    private static async Task WriteJsonAsync(
        HttpContext context,
        HttpStatusCode status,
        string json)
    {
        context.Response.StatusCode = (int)status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(json);
    }

    private async Task WriteStalledErrorAsync(HttpContext context)
    {
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(
            "{\"error\":{\"code\":\"provider_unavailable\",\"message\":\"Down\"");
        await context.Response.Body.FlushAsync();
        await _releaseStalledError.Task;
    }

    private async Task WriteStreamAsync(HttpContext context)
    {
        context.Response.StatusCode = 200;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";

        await SendFrameAsync(context, "metadata", MetadataFrame);
        await SendFrameAsync(
            context,
            "delta",
            """{"type":"delta","request_id":"req_stub","index":1,"delta":"hello "}""");

        // Hold the response open until the test has observed the first frames.
        // A client that buffers the whole body cannot get this far.
        await _releaseStream.Task;

        await SendFrameAsync(
            context,
            "delta",
            """{"type":"delta","request_id":"req_stub","index":2,"delta":"world"}""");
        await SendFrameAsync(
            context,
            "done",
            """{"type":"done","request_id":"req_stub","index":3,"finish_reason":"stop","usage":{"prompt_tokens":2,"completion_tokens":2,"total_tokens":4}}""");

        _streamFinished.TrySetResult();
    }

    private static async Task SendFrameAsync(HttpContext context, string name, string json)
    {
        await context.Response.WriteAsync($"event: {name}\ndata: {json}\n\n");
        await context.Response.Body.FlushAsync();
    }
}
