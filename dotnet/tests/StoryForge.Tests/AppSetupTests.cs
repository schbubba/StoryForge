using Microsoft.Extensions.Configuration;
using StoryForge.App;

namespace StoryForge.Tests;

public sealed class AppSetupTests
{
    [Fact]
    public void Binds_the_inference_section()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "http://127.0.0.1:8099",
                ["StoryForge:Inference:RequestTimeout"] = "00:00:30",
                ["StoryForge:Inference:StreamIdleTimeout"] = "00:00:05",
                ["StoryForge:Inference:BearerToken"] = "inf_test_key",
            })
            .Build();

        var options = AppSetup.BindInferenceOptions(configuration);

        Assert.Equal(new Uri("http://127.0.0.1:8099"), options.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(30), options.RequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), options.StreamIdleTimeout);
        Assert.Equal("inf_test_key", options.BearerToken);
    }

    [Fact]
    public void Uses_the_client_defaults_when_the_section_is_absent()
    {
        var options = AppSetup.BindInferenceOptions(new ConfigurationBuilder().Build());

        Assert.Equal(new Uri("http://127.0.0.1:8080"), options.BaseAddress);
        Assert.Equal(TimeSpan.FromMinutes(10), options.RequestTimeout);
    }

    [Fact]
    public void Ignores_settings_outside_the_inference_section()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "http://127.0.0.1:8099",
                ["Inference:BaseAddress"] = "http://127.0.0.1:9999",
            })
            .Build();

        Assert.Equal(
            new Uri("http://127.0.0.1:8099"),
            AppSetup.BindInferenceOptions(configuration).BaseAddress);
    }

    [Fact]
    public void Binds_a_remote_https_runtime_with_bearer_and_timeouts()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "https://runtime.example:8443",
                ["StoryForge:Inference:BearerToken"] = "inf_remote_key",
                ["StoryForge:Inference:RequestTimeout"] = "00:20:00",
                ["StoryForge:Inference:StreamIdleTimeout"] = "00:02:00",
            })
            .Build();

        var options = AppSetup.BindInferenceOptions(configuration);

        Assert.Equal(new Uri("https://runtime.example:8443"), options.BaseAddress);
        Assert.Equal("inf_remote_key", options.BearerToken);
        Assert.Equal(TimeSpan.FromMinutes(20), options.RequestTimeout);
        Assert.Equal(TimeSpan.FromMinutes(2), options.StreamIdleTimeout);
    }

    [Fact]
    public void Binds_a_separate_runtime_admin_token_and_rejects_invalid_values()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "https://runtime.example:8443",
                ["StoryForge:Inference:BearerToken"] = "inf_step_key",
                ["StoryForge:Inference:AdminBearerToken"] = "inf_admin_key",
            })
            .Build();

        var options = AppSetup.BindInferenceOptions(configuration);

        Assert.Equal("inf_step_key", options.BearerToken);
        Assert.Equal("inf_admin_key", options.AdminBearerToken);
        var invalid = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:AdminBearerToken"] = "bad token",
            })
            .Build();
        Assert.Throws<ArgumentException>(
            () => AppSetup.BindInferenceOptions(invalid));
    }

    [Theory]
    [InlineData("ftp://example.test")]
    [InlineData("http://example.test:8080")]
    public void Rejects_an_unusable_base_address_at_startup(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = value,
            })
            .Build();

        Assert.Throws<ArgumentException>(() => AppSetup.BindInferenceOptions(configuration));
    }

    [Fact]
    public void Lets_a_later_source_override_the_file_value()
    {
        // appsettings.json is added first and environment variables second, so
        // this mirrors how the host resolves the same setting.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "http://127.0.0.1:8080",
            })
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "http://127.0.0.1:8099",
            })
            .Build();

        Assert.Equal(
            new Uri("http://127.0.0.1:8099"),
            AppSetup.BindInferenceOptions(configuration).BaseAddress);
    }
}
