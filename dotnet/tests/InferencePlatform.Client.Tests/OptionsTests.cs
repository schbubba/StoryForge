using System.Net;
using InferencePlatform.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace InferencePlatform.Client.Tests;

public sealed class OptionsTests
{
    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://example.com")]
    public void BaseAddress_must_be_an_absolute_http_url(string value)
    {
        var options = new InferenceServiceOptions { BaseAddress = new Uri(value, UriKind.RelativeOrAbsolute) };

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Theory]
    [InlineData("http://example.com:8080")]
    [InlineData("http://10.0.0.5:8080")]
    [InlineData("http://0.0.0.0:8080")]
    public void Plaintext_http_is_refused_for_a_non_loopback_host(string value)
    {
        var options = new InferenceServiceOptions { BaseAddress = new Uri(value) };

        var error = Assert.Throws<ArgumentException>(options.Validate);

        Assert.Contains("https", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://localhost:8080")]
    [InlineData("http://[::1]:8080")]
    [InlineData("https://example.com")]
    public void Loopback_http_and_remote_https_are_accepted(string value)
    {
        var options = new InferenceServiceOptions { BaseAddress = new Uri(value) };

        options.Validate();
    }

    [Fact]
    public void Timeouts_must_be_positive_or_infinite()
    {
        var options = new InferenceServiceOptions { RequestTimeout = TimeSpan.Zero };
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        options = new InferenceServiceOptions { StreamIdleTimeout = TimeSpan.FromSeconds(-5) };
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        options = new InferenceServiceOptions
        {
            RequestTimeout = Timeout.InfiniteTimeSpan,
            StreamIdleTimeout = Timeout.InfiniteTimeSpan,
        };
        options.Validate();
    }

    [Fact]
    public void MaxResponseBodyBytes_must_be_positive()
    {
        var options = new InferenceServiceOptions { MaxResponseBodyBytes = 0 };

        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }

    [Theory]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData("two words")]
    [InlineData("line\nbreak")]
    public void BearerToken_must_not_contain_whitespace_or_controls(string value)
    {
        var options = new InferenceServiceOptions { BearerToken = value };

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void Blank_BearerToken_leaves_authentication_disabled()
    {
        var options = new InferenceServiceOptions { BearerToken = "  " };

        options.Validate();
    }

    [Fact]
    public async Task AddInferenceServiceClient_registers_a_pooled_client()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInferenceServiceClient(options =>
        {
            options.BaseAddress = new Uri("http://localhost:8123");
            options.RequestTimeout = TimeSpan.FromMinutes(2);
        });

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IInferenceServiceClient>();

        Assert.IsType<InferenceServiceClient>(client);
        Assert.Equal(new Uri("http://localhost:8123"), provider.GetRequiredService<InferenceServiceOptions>().BaseAddress);

        // The typed client must own timeouts, so the underlying HttpClient must not
        // cut a long generation short on its own.
        var http = provider.GetRequiredService<IHttpClientFactory>()
            .CreateClient(nameof(IInferenceServiceClient));
        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);

        // Accept belongs to each generated request builder. A default header here
        // would be sent in addition to the builder's value and duplicate it.
        Assert.Empty(http.DefaultRequestHeaders.Accept);
    }
}
