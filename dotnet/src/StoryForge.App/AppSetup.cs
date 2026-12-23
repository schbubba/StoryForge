using InferencePlatform.Contracts;
using Microsoft.Extensions.Configuration;
using StoryForge.App.Web;

namespace StoryForge.App;

/// <summary>Composition settings shared by the host and its tests.</summary>
public static class AppSetup
{
    /// <summary>Configuration section that feeds <see cref="InferenceServiceOptions"/>.</summary>
    public const string InferenceSection = "StoryForge:Inference";

    /// <summary>Configuration section that feeds <see cref="HostRateLimitOptions"/>.</summary>
    public const string RateLimitingSection = "StoryForge:RateLimiting";

    /// <summary>Configuration section for optional remote audit listener settings.</summary>
    public const string AuditSection = "StoryForge:Audit";

    /// <summary>
    /// Binds the inference connection settings and validates them, so a bad
    /// address fails at startup instead of on the first step.
    /// </summary>
    public static InferenceServiceOptions BindInferenceOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new InferenceServiceOptions();
        configuration.GetSection(InferenceSection).Bind(options);
        options.Validate();
        return options;
    }

    /// <summary>Binds and validates the general host API rate limit settings.</summary>
    public static HostRateLimitOptions BindRateLimitOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new HostRateLimitOptions();
        configuration.GetSection(RateLimitingSection).Bind(options);
        if (options.Enabled)
        {
            options.Validate();
        }

        return options;
    }

    /// <summary>Reads the optional public HTTPS URL for the remote audit listener.</summary>
    public static string? BindAuditRemoteUrl(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[$"{AuditSection}:RemoteUrl"];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
