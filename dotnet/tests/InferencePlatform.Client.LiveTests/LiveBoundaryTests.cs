using InferencePlatform.Client;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using Xunit.Abstractions;

namespace InferencePlatform.Client.LiveTests;

/// <summary>
/// Exercises the complete C#-to-Python boundary against a running service.
/// </summary>
/// <remarks>
/// <para>
/// The test is opt-in: it runs only when <c>INFERENCE_SERVICE_URL</c> is set, for
/// example <c>http://127.0.0.1:8099</c>. No provider or model id is hardcoded;
/// the test discovers what the service exposes and adapts.
/// </para>
/// <para>
/// Without an engine the service legitimately reports no models. In that case the
/// catalog and the standardised error path are still verified, and the test says
/// so in its output instead of pretending generation succeeded.
/// </para>
/// </remarks>
public sealed class LiveBoundaryTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Exercises_discovery_inference_streaming_and_errors()
    {
        var url = Environment.GetEnvironmentVariable("INFERENCE_SERVICE_URL");
        if (string.IsNullOrWhiteSpace(url))
        {
            output.WriteLine(
                "INFERENCE_SERVICE_URL is not set; live boundary test skipped. "
                + "Start the service and re-run with the variable set.");
            return;
        }

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var client = new InferenceServiceClient(
            http,
            new InferenceServiceOptions
            {
                BaseAddress = new Uri(url),
                RequestTimeout = TimeSpan.FromMinutes(5),
                StreamIdleTimeout = TimeSpan.FromMinutes(2),
            });

        // 1. Connect and read aggregate health.
        var health = await client.GetHealthAsync();
        output.WriteLine($"health: status={health.Status} service={health.Service} version={health.Version} contract={health.ContractVersion}");
        Assert.Equal(InferenceContract.Version, health.ContractVersion);
        Assert.False(string.IsNullOrWhiteSpace(health.Service));

        // 2. Discover providers.
        var providers = await client.ListProvidersAsync();
        output.WriteLine($"providers: {string.Join(", ", providers.Select(provider => $"{provider.ProviderId}={provider.Status}"))}");
        Assert.All(providers, provider => Assert.False(string.IsNullOrWhiteSpace(provider.ProviderId)));
        foreach (var provider in providers)
        {
            var detailed = await client.GetProviderAsync(provider.ProviderId);
            Assert.Equal(provider.ProviderId, detailed.ProviderId);
            Assert.Equal(provider.Status, detailed.Status);
        }

        // 3. Discover models.
        var models = await client.ListModelsAsync();
        output.WriteLine($"models: {string.Join(", ", models.Select(model => model.QualifiedId))}");
        if (providers.Count > 0)
        {
            var first = providers[0];
            var providerModels = await client.ListProviderModelsAsync(first.ProviderId);
            Assert.All(providerModels, model => Assert.Equal(first.ProviderId, model.ProviderId));
        }

        // 4. Capabilities and health details.
        var capabilities = await client.GetCapabilitiesAsync();
        output.WriteLine($"capabilities: {string.Join(", ", capabilities.Capabilities)}");
        Assert.All(
            models,
            model => Assert.Contains(model.ProviderId, capabilities.Providers.Select(provider => provider.ProviderId)));

        // 5 and 6. Inference and streaming, using whatever the service exposes.
        var model = models.FirstOrDefault(candidate => candidate.Capabilities.Values.Contains("streaming"))
            ?? models.FirstOrDefault();

        if (model is null)
        {
            output.WriteLine("No model is available; verifying the standardised error path instead.");
            var unavailable = await Assert.ThrowsAsync<InferenceServiceException>(
                () => client.InferAsync(TextRequest(null, null)));
            output.WriteLine($"inference without a model: status={unavailable.StatusCode} code={unavailable.ErrorCode}");
            Assert.NotNull(unavailable.ErrorCode);
        }
        else
        {
            output.WriteLine($"using model: {model.QualifiedId}");

            var result = await client.InferAsync(TextRequest(model.ModelId, model.ProviderId));
            output.WriteLine(
                $"sync result: request={result.RequestId} finish={result.FinishReason} "
                + $"tokens={result.Usage.TotalTokens} chars={result.Output.Text.Length}");
            Assert.False(string.IsNullOrEmpty(result.RequestId));
            Assert.Equal(model.ProviderId, result.ProviderId);

            var events = new List<InferenceStreamEvent>();
            await foreach (var streamEvent in client.StreamAsync(TextRequest(model.ModelId, model.ProviderId)))
            {
                events.Add(streamEvent);
            }

            output.WriteLine($"stream events: {events.Count} ({string.Join(", ", events.Select(item => item.Kind).Distinct())})");
            Assert.Equal(StreamEventKind.Metadata, events[0].Kind);
            Assert.Equal(StreamEventKind.Done, events[^1].Kind);
            Assert.Contains(events, item => item.Kind == StreamEventKind.Delta);
            Assert.All(events, item => Assert.False(string.IsNullOrEmpty(item.RequestId)));
        }

        // 7. A standardised service error.
        var missing = $"missing-{Guid.NewGuid():N}";
        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GetModelAsync(missing));
        output.WriteLine($"error path: status={exception.StatusCode} code={exception.ErrorCode} retryable={exception.Retryable}");
        Assert.Equal(404, exception.StatusCode);
        Assert.Equal("model_not_found", exception.ErrorCode);

        // 8. Clean shutdown: the client owns no background work, so disposing the
        // transport must be enough to leave no open stream or pending request.
        http.Dispose();
    }

    private static InferenceRequest TextRequest(string? modelId, string? providerId) => new()
    {
        Model = modelId,
        Provider = providerId,
        Parameters = new GenerationParameters { MaxTokens = 16, Temperature = 0.0 },
        Messages = new[]
        {
            new ChatMessage { Role = MessageRole.User, Content = "Reply with a single short sentence." },
        },
    };
}

