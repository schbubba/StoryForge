using InferencePlatform.Client;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Client.StubServerTests;

/// <summary>
/// End-to-end tests against a real HTTP listener on loopback. They exercise
/// routing, header handling, JSON and chunked SSE over a socket, so CI can run
/// them without a Python service, an engine or a model.
/// </summary>
public sealed class StubServerEndToEndTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static InferenceServiceClient CreateClient(StubInferenceServer server, HttpClient http) =>
        new(
            http,
            new InferenceServiceOptions
            {
                BaseAddress = server.BaseAddress,
                RequestTimeout = TimeSpan.FromSeconds(30),
                StreamIdleTimeout = TimeSpan.FromSeconds(10),
            });

    private static InferenceRequest SimpleRequest() => new()
    {
        Model = "stub-7b",
        Provider = "stub",
        Parameters = new GenerationParameters { MaxTokens = 16, Temperature = 0.0 },
        Messages = new[] { new ChatMessage { Role = MessageRole.User, Content = "hello" } },
    };

    private static Task<bool> NextAsync(IAsyncEnumerator<InferenceStreamEvent> enumerator) =>
        enumerator.MoveNextAsync().AsTask().WaitAsync(Patience);

    [Fact]
    public async Task Discovery_reads_health_providers_models_and_capabilities()
    {
        await using var server = await StubInferenceServer.StartAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = CreateClient(server, http);

        var health = await client.GetHealthAsync();
        var providers = await client.ListProvidersAsync();
        var models = await client.ListModelsAsync("stub");
        var capabilities = await client.GetCapabilitiesAsync();

        Assert.Equal(HealthStatus.Healthy, health.Status);
        Assert.Equal("stub-inference", health.Service);
        Assert.Equal(InferenceContract.Version, health.ContractVersion);

        var provider = Assert.Single(providers);
        Assert.Equal("stub", provider.ProviderId);
        Assert.Equal(ProviderStatus.Available, provider.Status);
        Assert.Contains("streaming", provider.Capabilities.Values);

        var model = Assert.Single(models);
        Assert.Equal("stub:stub-7b", model.QualifiedId);
        Assert.Equal(ModelState.Loaded, model.State);
        Assert.Equal(17_000_000_000L, model.SizeBytes);

        Assert.Contains("streaming", capabilities.Capabilities);
        Assert.Equal("stub-7b", Assert.Single(capabilities.Models).ModelId);

        Assert.Equal(
            new[] { "/v1/health", "/v1/providers", "/v1/models", "/v1/capabilities" },
            server.Requests.Select(request => request.Path));
    }

    [Fact]
    public async Task Sync_inference_posts_the_request_and_maps_the_result()
    {
        await using var server = await StubInferenceServer.StartAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = CreateClient(server, http);

        var result = await client.InferAsync(SimpleRequest());

        Assert.Equal("req_stub", result.RequestId);
        Assert.Equal("stub", result.ProviderId);
        Assert.Equal("stub-7b", result.ModelId);
        Assert.Equal("stubbed reply", result.Output.Text);
        Assert.Equal(FinishReason.Stop, result.FinishReason);
        Assert.Equal(4, result.Usage.TotalTokens);

        var request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/v1/inference", request.Path);
        // Exactly the builder's value: a default header would duplicate it.
        Assert.Equal("application/json", request.Accept);
        Assert.Contains("\"model\":\"stub-7b\"", request.Body);
        Assert.Contains("\"messages\"", request.Body);
    }

    [Fact]
    public async Task Streaming_delivers_frames_before_the_response_finishes()
    {
        await using var server = await StubInferenceServer.StartAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = CreateClient(server, http);

        var events = new List<InferenceStreamEvent>();
        await using var enumerator = client.StreamAsync(SimpleRequest()).GetAsyncEnumerator();

        Assert.True(await NextAsync(enumerator));
        events.Add(enumerator.Current);
        Assert.True(await NextAsync(enumerator));
        events.Add(enumerator.Current);

        // The server is still holding the response open. Reaching this point means
        // the client consumed the first frames instead of buffering the body.
        Assert.False(server.StreamFinished);
        server.ReleaseStream();

        while (await NextAsync(enumerator))
        {
            events.Add(enumerator.Current);
        }

        Assert.Equal(
            new[] { StreamEventKind.Metadata, StreamEventKind.Delta, StreamEventKind.Delta, StreamEventKind.Done },
            events.Select(item => item.Kind));
        Assert.Equal("hello world", string.Concat(events.Select(item => item.Delta)));
        Assert.Equal("stub-engine", events[0].Metadata["engine"].GetString());
        Assert.Equal("direct", events[0].Metadata["route"].GetString());
        Assert.Equal(FinishReason.Stop, events[^1].FinishReason);
        Assert.Equal(4, events[^1].Usage!.TotalTokens);
        Assert.True(server.StreamFinished);

        var request = Assert.Single(server.Requests);
        Assert.Equal("/v1/inference/stream", request.Path);
        Assert.Contains("text/event-stream", request.Accept);
        Assert.Contains("\"model\":\"stub-7b\"", request.Body);
    }

    [Fact]
    public async Task A_streaming_error_body_that_stalls_times_out()
    {
        await using var server = await StubInferenceServer.StartAsync();
        server.StallErrorBody = true;
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = new InferenceServiceClient(
            http,
            new InferenceServiceOptions
            {
                BaseAddress = server.BaseAddress,
                RequestTimeout = TimeSpan.FromMilliseconds(250),
                StreamIdleTimeout = TimeSpan.FromSeconds(10),
            });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        try
        {
            var exception = await Assert.ThrowsAsync<TimeoutException>(async () =>
            {
                await foreach (var _ in client.StreamAsync(SimpleRequest(), cancellation.Token))
                {
                }
            });

            Assert.Contains("error body", exception.Message);
        }
        finally
        {
            server.ReleaseStalledError();
        }
    }

    [Fact]
    public async Task An_error_response_surfaces_the_service_envelope()
    {
        await using var server = await StubInferenceServer.StartAsync();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = CreateClient(server, http);

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GetModelAsync("missing-model"));

        Assert.Equal(404, exception.StatusCode);
        Assert.Equal("model_not_found", exception.ErrorCode);
        Assert.Equal("Model not found", exception.Message);
        Assert.False(exception.Retryable);
        Assert.Equal("stub", exception.Details["searched"][0].GetString());

        var request = Assert.Single(server.Requests);
        Assert.Equal("/v1/models/missing-model", request.Path);
    }
}
