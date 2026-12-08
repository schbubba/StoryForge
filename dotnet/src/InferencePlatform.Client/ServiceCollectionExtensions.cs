using InferencePlatform.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace InferencePlatform.Client;

/// <summary>Dependency-injection registration for <see cref="IInferenceServiceClient"/>.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers a typed <see cref="IInferenceServiceClient"/> over a pooled
    /// <see cref="HttpClient"/>.
    /// </summary>
    /// <remarks>
    /// The <see cref="HttpClient"/> timeout is disabled on purpose: the client
    /// applies <see cref="InferenceServiceOptions.RequestTimeout"/> itself so a
    /// streaming response is bounded by the idle timeout between frames rather
    /// than by a single wall-clock limit.
    /// </remarks>
    public static IHttpClientBuilder AddInferenceServiceClient(
        this IServiceCollection services,
        InferenceServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        services.AddSingleton(options);
        return services
            .AddHttpClient<IInferenceServiceClient, InferenceServiceClient>(client =>
            {
                // Accept is set per request by the generated builders (application/json,
                // or text/event-stream for the stream route). A default here would be
                // sent in addition to the builder's value, duplicating the header.
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(CreatePrimaryHandler);
    }

    /// <summary>
    /// Creates the primary handler for the inference client. Redirects are not
    /// followed: the contract never needs one, and following it would re-send the
    /// prompt body to whatever origin the service names.
    /// </summary>
    internal static HttpClientHandler CreatePrimaryHandler() =>
        new() { AllowAutoRedirect = false };

    /// <summary>Registers the client, configuring its options in place.</summary>
    public static IHttpClientBuilder AddInferenceServiceClient(
        this IServiceCollection services,
        Action<InferenceServiceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new InferenceServiceOptions();
        configure(options);
        return services.AddInferenceServiceClient(options);
    }
}
