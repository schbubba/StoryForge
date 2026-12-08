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

}
