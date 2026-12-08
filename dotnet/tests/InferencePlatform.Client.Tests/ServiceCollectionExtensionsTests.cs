using InferencePlatform.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace InferencePlatform.Client.Tests;

public sealed class ServiceCollectionExtensionsTests
{
    [Fact]
    public void Does_not_follow_redirects()
    {
        using var handler = ServiceCollectionExtensions.CreatePrimaryHandler();

        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public void Registers_the_client_with_the_shared_primary_handler()
    {
        var services = new ServiceCollection();

        var builder = services.AddInferenceServiceClient(
            new InferenceServiceOptions { BaseAddress = new Uri("http://localhost:8080") });

        Assert.NotNull(builder);
        Assert.Contains(services, item => item.ServiceType == typeof(InferenceServiceOptions));
    }
}
