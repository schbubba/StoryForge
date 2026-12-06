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

    /// <summary>Health returned by <see cref="GetHealthAsync"/>; unset throws.</summary>
    public ServiceHealth? Health { get; set; }

    /// <summary>Models returned by <see cref="ListModelsAsync"/>.</summary>
    public IReadOnlyList<ModelDescriptor> Models { get; set; } = Array.Empty<ModelDescriptor>();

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
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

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
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<CapabilityReport> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<InferenceResult> InferAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<string> GetMetricsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
