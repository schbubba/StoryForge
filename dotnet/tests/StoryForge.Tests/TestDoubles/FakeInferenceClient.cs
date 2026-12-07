using System.Net.Http;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace StoryForge.Tests.TestDoubles;

/// <summary>
/// An <see cref="IInferenceServiceClient"/> whose stream is supplied by the
/// test. Every other operation fails loudly: the drafting service must not need
/// them.
/// </summary>
internal sealed class FakeInferenceClient : IInferenceServiceClient
{
    private readonly Func<CancellationToken, IAsyncEnumerable<InferenceStreamEvent>> _stream;

    public FakeInferenceClient(params InferenceStreamEvent[] events)
        : this(_ => SampleData.Async(events))
    {
    }

    public FakeInferenceClient(Func<CancellationToken, IAsyncEnumerable<InferenceStreamEvent>> stream)
    {
        _stream = stream;
    }

    public InferenceRequest? LastRequest { get; private set; }

    /// <summary>Request supplied to <see cref="InferAsync"/>.</summary>
    public InferenceRequest? LastInferenceRequest { get; private set; }

    public int InferCallCount { get; private set; }

    /// <summary>Result returned by <see cref="InferAsync"/>; unset throws.</summary>
    public InferenceResult? InferenceResult { get; set; }

    /// <summary>Optional handler that takes precedence over <see cref="InferenceResult"/>.</summary>
    public Func<InferenceRequest, CancellationToken, Task<InferenceResult>>? InferHandler { get; set; }

    /// <summary>Health returned by <see cref="GetHealthAsync"/>; unset throws.</summary>
    public ServiceHealth? Health { get; set; }

    /// <summary>Models returned by <see cref="ListModelsAsync"/>.</summary>
    public IReadOnlyList<ModelDescriptor> Models { get; set; } = Array.Empty<ModelDescriptor>();

    /// <summary>Provider returned by <see cref="GetProviderAsync"/>; unset throws.</summary>
    public ProviderDescriptor? Provider { get; set; }

    /// <summary>Model returned by <see cref="GetModelAsync"/>; unset throws.</summary>
    public ModelDescriptor? Model { get; set; }

    /// <summary>When set, discovery calls fault with it instead of answering.</summary>
    public Exception? DiscoveryFailure { get; set; }

    public IAsyncEnumerable<InferenceStreamEvent> StreamAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        return _stream(cancellationToken);
    }

    public Task<ServiceHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        if (DiscoveryFailure is not null)
        {
            return Task.FromException<ServiceHealth>(DiscoveryFailure);
        }

        return Health is null
            ? throw new NotSupportedException()
            : Task.FromResult(Health);
    }

    public Task<IReadOnlyList<ProviderDescriptor>> ListProvidersAsync(
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ProviderDescriptor> GetProviderAsync(
        string providerId,
        CancellationToken cancellationToken = default) =>
        Provider is null
            ? throw new NotSupportedException()
            : Task.FromResult(Provider);

    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        string? providerId = null,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        if (DiscoveryFailure is not null)
        {
            return Task.FromException<IReadOnlyList<ModelDescriptor>>(DiscoveryFailure);
        }

        return Task.FromResult(Models);
    }

    public Task<IReadOnlyList<ModelDescriptor>> ListProviderModelsAsync(
        string providerId,
        bool refresh = false,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ModelDescriptor> GetModelAsync(
        string modelId,
        string? providerId = null,
        CancellationToken cancellationToken = default)
    {
        if (Model is not null)
        {
            return Task.FromResult(Model);
        }

        return Models.FirstOrDefault(model =>
                string.Equals(model.ModelId, modelId, StringComparison.Ordinal)
                && (providerId is null
                    || string.Equals(model.ProviderId, providerId, StringComparison.Ordinal)))
            is ModelDescriptor match
                ? Task.FromResult(match)
                : throw new NotSupportedException();
    }

    public Task<ModelDescriptor> LoadModelAsync(
        string providerId,
        string modelId,
        ModelLoadOptions? options = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UnloadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<CapabilityReport> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<InferenceResult> InferAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        InferCallCount++;
        LastInferenceRequest = request;

        if (InferHandler is not null)
        {
            return InferHandler(request, cancellationToken);
        }

        return InferenceResult is null
            ? throw new NotSupportedException()
            : Task.FromResult(InferenceResult);
    }

    /// <summary>Result returned by <see cref="GenerateMediaAsync"/>; unset throws.</summary>
    public MediaGenerationResult? MediaResult { get; set; }

    /// <summary>Optional handler that takes precedence over <see cref="MediaResult"/>.</summary>
    public Func<MediaGenerationRequest, CancellationToken, Task<MediaGenerationResult>>?
        MediaHandler { get; set; }

    public MediaGenerationRequest? LastMediaRequest { get; private set; }

    public Task<MediaGenerationResult> GenerateMediaAsync(
        MediaGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        LastMediaRequest = request;
        if (MediaHandler is not null)
        {
            return MediaHandler(request, cancellationToken);
        }

        return MediaResult is null
            ? throw new NotSupportedException()
            : Task.FromResult(MediaResult);
    }

    public Task<string> GetMetricsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
