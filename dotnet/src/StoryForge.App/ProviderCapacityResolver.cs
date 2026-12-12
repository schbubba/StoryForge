using InferencePlatform.Contracts;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.App;

/// <summary>
/// Reports the concurrency a provider advertises, or null when the request does
/// not name a provider and the service chooses one.
/// </summary>
public interface IProviderCapacityResolver
{
    Task<int?> GetMaxConcurrencyAsync(
        InferenceTarget target,
        CancellationToken cancellationToken = default);
}

/// <summary>Reads capacity from the selected provider's catalog entry.</summary>
public sealed class ProviderCapacityResolver : IProviderCapacityResolver
{
    private readonly IInferenceServiceClient _client;

    public ProviderCapacityResolver(IInferenceServiceClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task<int?> GetMaxConcurrencyAsync(
        InferenceTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(target.ProviderId))
        {
            return null;
        }

        var provider = await _client
            .GetProviderAsync(target.ProviderId, cancellationToken)
            .ConfigureAwait(false);
        return Math.Max(1, provider.Capabilities.MaxConcurrency);
    }
}
