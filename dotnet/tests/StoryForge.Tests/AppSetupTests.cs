using Microsoft.Extensions.Configuration;
using StoryForge.App;
using StoryForge.ShortDrama.Episodes;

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
    public void Binds_the_tokens_per_word_ratio()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Drafting:TokensPerWord"] = "1.2",
            })
            .Build();

        Assert.Equal(1.2, AppSetup.BindDraftingOptions(configuration).TokensPerWord);
    }

    [Fact]
    public void Defaults_the_tokens_per_word_ratio()
    {
        var configuration = new ConfigurationBuilder().Build();

        Assert.Equal(
            DraftingOptions.DefaultTokensPerWord,
            AppSetup.BindDraftingOptions(configuration).TokensPerWord);
    }

    [Fact]
    public void Rejects_an_unusable_tokens_per_word_ratio_at_startup()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Drafting:TokensPerWord"] = "0",
            })
            .Build();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => AppSetup.BindDraftingOptions(configuration));
    }

    [Fact]
    public void Binds_sampling_parameters()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Drafting:Temperature"] = "0.7",
                ["StoryForge:Drafting:Seed"] = "42",
            })
            .Build();

        var options = AppSetup.BindDraftingOptions(configuration);

        Assert.Equal(0.7, options.Temperature);
        Assert.Equal(42, options.Seed);
    }

    [Fact]
    public void Rejects_a_temperature_outside_the_supported_range_at_startup()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Drafting:Temperature"] = "2.5",
            })
            .Build();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => AppSetup.BindDraftingOptions(configuration));
    }

    [Fact]
    public void Binds_the_drafts_directory()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Drafts:Directory"] = "records",
            })
            .Build();

        Assert.Equal("records", AppSetup.BindDraftDirectory(configuration));
    }

    [Fact]
    public void Falls_back_to_the_default_drafts_directory()
    {
        var configuration = new ConfigurationBuilder().Build();

        Assert.Equal("drafts", AppSetup.BindDraftDirectory(configuration));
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
