using StoryForge.Core.Projects;

namespace StoryForge.Tests;

/// <summary>Project settings hold safe hints only; secrets and host keys are refused.</summary>
public sealed class ProjectSettingsTests
{
    [Fact]
    public void Settings_round_trip_their_safe_values()
    {
        var settings = ProjectSettings.Parse(
            """
            {
              "version": 1,
              "defaultProvider": "local",
              "defaultModel": "story-model",
              "requireApproval": true,
              "reviewer": "sam",
              "retentionPolicy": "archive"
            }
            """);

        Assert.Equal(1, settings.Version);
        Assert.Equal("local", settings.DefaultProvider);
        Assert.Equal("story-model", settings.DefaultModel);
        Assert.True(settings.RequireApproval);
        Assert.Equal("sam", settings.Reviewer);
        Assert.Equal("archive", settings.RetentionPolicy);

        var stored = settings.ToJson();
        Assert.Equal(settings, ProjectSettings.Parse(stored));
        Assert.DoesNotContain("key", stored, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settings_refuse_unknown_keys_with_the_allowed_list()
    {
        var error = Assert.Throws<ArgumentException>(
            () => ProjectSettings.Parse("""{"favouriteColour":"blue"}"""));

        Assert.Contains("Unknown project setting 'favouriteColour'", error.Message);
        Assert.Contains("defaultProvider", error.Message);
        Assert.Contains("retentionPolicy", error.Message);
    }

    [Fact]
    public void Settings_refuse_credential_like_keys_and_values()
    {
        var keyError = Assert.Throws<ArgumentException>(
            () => ProjectSettings.Parse("""{"apiKey":"abc"}"""));
        Assert.Contains("stay host-wide", keyError.Message);

        var valueError = Assert.Throws<ArgumentException>(
            () => ProjectSettings.Parse(
                """{"defaultProvider":"sk-abcdefghijklmnopqrstuvwxyz"}"""));
        Assert.Contains("looks like a credential", valueError.Message);

        var hexToken = Assert.Throws<ArgumentException>(
            () => ProjectSettings.Parse(
                """{"defaultModel":"0123456789abcdef0123456789abcdef01234567"}"""));
        Assert.Contains("looks like a credential", hexToken.Message);
    }

    [Fact]
    public void Settings_accept_real_provider_and_model_ids()
    {
        var settings = ProjectSettings.Parse(
            """
            {
              "defaultProvider": "accounts/fireworks/models/llama-v3p1-70b-instruct",
              "defaultModel": "deepseek-ai/DeepSeek-V3-0324-verylongmodelname",
              "reviewer": "sam.long-reviewer-handle"
            }
            """);

        Assert.StartsWith("accounts/fireworks/", settings.DefaultProvider);
        Assert.StartsWith("deepseek-ai/", settings.DefaultModel);
        Assert.Equal("sam.long-reviewer-handle", settings.Reviewer);
    }

    [Fact]
    public void Settings_refuse_a_future_version_and_other_retention()
    {
        Assert.Throws<ArgumentException>(
            () => ProjectSettings.Parse("""{"version":2}"""));
        var error = Assert.Throws<ArgumentException>(
            () => ProjectSettings.Parse("""{"retentionPolicy":"delete"}"""));
        Assert.Contains("must be 'archive'", error.Message);
    }

    [Fact]
    public void Empty_settings_are_the_defaults()
    {
        Assert.Equal(ProjectSettings.Empty, ProjectSettings.Parse(null));
        Assert.Equal(ProjectSettings.Empty, ProjectSettings.Parse("{}"));
    }
}
