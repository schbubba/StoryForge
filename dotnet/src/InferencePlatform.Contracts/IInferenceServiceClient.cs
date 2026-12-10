using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Contracts;

/// <summary>
/// Application-facing view of the Python inference service.
/// </summary>
/// <remarks>
/// <para>
/// Every member maps to one published operation. Nothing here mentions a
/// provider, an engine, a GPU or a model family: selection and capability
/// decisions are made by the service from the request, so the C# application
/// stays independent of the engine behind the service and of anything that
/// replaces it.
/// </para>
/// <para>
/// Failures surface as <see cref="InferenceServiceException"/> carrying the
/// service's normalised error envelope. Cancellation surfaces as
/// <see cref="OperationCanceledException"/>; a client-side timeout surfaces as
/// <see cref="TimeoutException"/>. No member silently returns a partial result.
/// </para>
/// </remarks>
public interface IInferenceServiceClient
{
    /// <summary>
    /// Aggregate service and provider health.
    /// </summary>
    /// <remarks>
    /// An unhealthy service answers 503 with the same body shape. That body is
    /// returned here rather than thrown, because "unhealthy" is the answer the
    /// caller asked for; transport failures and malformed bodies still throw.
    /// </remarks>
    Task<ServiceHealth> GetHealthAsync(CancellationToken cancellationToken = default);

    /// <summary>Providers registered with the service.</summary>
    Task<IReadOnlyList<ProviderDescriptor>> ListProvidersAsync(CancellationToken cancellationToken = default);

    /// <summary>One provider descriptor.</summary>
    /// <exception cref="InferenceServiceException">Unknown provider (404) or any other service error.</exception>
    Task<ProviderDescriptor> GetProviderAsync(string providerId, CancellationToken cancellationToken = default);

    /// <summary>Models known to the service, optionally restricted to one provider.</summary>
    /// <param name="providerId">Restrict to one provider; <see langword="null"/> lists every provider.</param>
    /// <param name="refresh">
    /// Bypass the service's model cache. Concurrent refreshes coalesce server-side.
    /// </param>
    Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        string? providerId = null,
        bool refresh = false,
        CancellationToken cancellationToken = default);

    /// <summary>Models exposed by one provider.</summary>
    Task<IReadOnlyList<ModelDescriptor>> ListProviderModelsAsync(
        string providerId,
        bool refresh = false,
        CancellationToken cancellationToken = default);

    /// <summary>One model's metadata and capabilities.</summary>
    /// <param name="modelId">Model id, or a provider-qualified <c>provider:model</c> id.</param>
    /// <param name="providerId">Disambiguates a model id exposed by several providers.</param>
    Task<ModelDescriptor> GetModelAsync(
        string modelId,
        string? providerId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Asks a provider to load a model and returns its refreshed metadata.</summary>
    Task<ModelDescriptor> LoadModelAsync(
        string providerId,
        string modelId,
        ModelLoadOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Asks a provider to unload a model it currently holds.</summary>
    Task UnloadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default);

    /// <summary>Capabilities actually available across all registered providers.</summary>
    Task<CapabilityReport> GetCapabilitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>Executes one inference request and returns the complete result.</summary>
    Task<InferenceResult> InferAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes one streaming inference request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Events are yielded in wire order: <c>metadata</c>, zero or more
    /// <c>delta</c>, then exactly one terminal event.
    /// </para>
    /// <para>
    /// Iteration never ends just because the connection closed. It ends normally
    /// only after a <see cref="StreamEventKind.Done"/> event. A terminal
    /// <see cref="StreamEventKind.Error"/> event is yielded and then thrown as
    /// <see cref="InferenceStreamException"/>, and a stream that closes without a
    /// terminal event throws the same exception. Callers therefore cannot mistake
    /// truncation for completion.
    /// </para>
    /// <para>Request failures before the first frame throw <see cref="InferenceServiceException"/>.</para>
    /// </remarks>
    IAsyncEnumerable<InferenceStreamEvent> StreamAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes one media generation request and returns the generated bytes
    /// with their provenance.
    /// </summary>
    /// <remarks>
    /// Generation happens in the service. The orchestrator stores the returned
    /// assets and records lineage; it never runs an engine itself.
    /// </remarks>
    Task<MediaGenerationResult> GenerateMediaAsync(
        MediaGenerationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Prometheus text exposition for the service, when metrics are enabled.</summary>
    Task<string> GetMetricsAsync(CancellationToken cancellationToken = default);
}
