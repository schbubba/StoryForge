using InferencePlatform.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace InferencePlatform.Client.StubServerTests;

/// <summary>
/// A redirect from the service must surface as an error. Following it would
/// re-send the prompt body to whatever origin the response names.
/// </summary>
public sealed class RedirectTests
{
    [Fact]
    public async Task A_redirect_is_reported_and_the_target_is_never_requested()
    {
        await using var server = await StubInferenceServer.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInferenceServiceClient(options =>
        {
            options.BaseAddress = new Uri(server.BaseAddress, "/redirect/");
            options.RequestTimeout = TimeSpan.FromSeconds(30);
        });
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IInferenceServiceClient>();

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GetHealthAsync());

        Assert.Equal(307, exception.StatusCode);
        Assert.DoesNotContain(
            server.Requests,
            request => string.Equals(request.Path, "/v1/health", StringComparison.Ordinal));
    }
}
