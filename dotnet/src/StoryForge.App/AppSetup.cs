using InferencePlatform.Contracts;
using Microsoft.Extensions.Configuration;
using StoryForge.App.Web;
using StoryForge.App.Web.Calendar;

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

    /// <summary>
    /// Binds and validates Google Calendar settings. Non-secret settings come
    /// from the configuration section; the client secret comes only from the
    /// process environment. Command-line flags override non-secret values.
    /// </summary>
    public static CalendarGoogleOptions BindGoogleCalendarOptions(
        IConfiguration configuration,
        CalendarGoogleOptions? commandLine = null,
        string? clientSecret = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = CalendarGoogleOptions.FromConfiguration(
            configuration,
            clientSecret ?? Environment.GetEnvironmentVariable(
                CalendarGoogleOptions.ClientSecretEnvironmentVariable));
        if (commandLine is not null)
        {
            options = options with
            {
                Enabled = options.Enabled || commandLine.Enabled,
                TwoWayEnabled = options.TwoWayEnabled || commandLine.TwoWayEnabled,
                ClientId = string.IsNullOrWhiteSpace(commandLine.ClientId)
                    ? options.ClientId
                    : commandLine.ClientId,
                RedirectUri = string.IsNullOrWhiteSpace(commandLine.RedirectUri)
                    ? options.RedirectUri
                    : commandLine.RedirectUri,
            };
        }

        return options.Validate();
    }

    /// <summary>Reads the optional public HTTPS URL for the remote audit listener.</summary>
    public static string? BindAuditRemoteUrl(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[$"{AuditSection}:RemoteUrl"];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
