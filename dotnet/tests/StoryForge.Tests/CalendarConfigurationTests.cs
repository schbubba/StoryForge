using Microsoft.Extensions.Configuration;
using StoryForge.App;
using StoryForge.App.Web;
using StoryForge.App.Web.Calendar;

namespace StoryForge.Tests;

/// <summary>
/// Host configuration tests for optional Google Calendar enablement and the
/// separate two-way sync gate. No test uses live Google credentials.
/// </summary>
public sealed class CalendarConfigurationTests
{
    private static IConfiguration Configuration(
        params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(pair =>
                new KeyValuePair<string, string?>(pair.Key, pair.Value)))
            .Build();

    [Fact]
    public void Defaults_are_disabled_and_valid()
    {
        var options = new CalendarGoogleOptions();

        Assert.False(options.Enabled);
        Assert.False(options.TwoWayEnabled);
        Assert.False(options.UseFakeProvider);
        Assert.Same(options, options.Validate());
    }

    [Fact]
    public void Configuration_binds_non_secret_settings_and_separate_secret()
    {
        var configuration = Configuration(
            ("StoryForge:GoogleCalendar:Enabled", "true"),
            ("StoryForge:GoogleCalendar:TwoWayEnabled", "true"),
            ("StoryForge:GoogleCalendar:ClientId", "client-id"),
            ("StoryForge:GoogleCalendar:RedirectUri", "http://127.0.0.1:5180/callback"),
            ("StoryForge:GoogleCalendar:OAuthVerificationOwner", "oauth-owner"),
            ("StoryForge:GoogleCalendar:LegalOwner", "legal-owner"),
            ("StoryForge:GoogleCalendar:PublicHostingOwner", "hosting-owner"));

        var options = CalendarGoogleOptions.FromConfiguration(
            configuration, "env-only-secret").Validate();

        Assert.True(options.Enabled);
        Assert.True(options.TwoWayEnabled);
        Assert.Equal("client-id", options.ClientId);
        Assert.Equal("env-only-secret", options.ClientSecret);
        Assert.Equal("http://127.0.0.1:5180/callback", options.RedirectUri);
        Assert.Equal("oauth-owner", options.OAuthVerificationOwner);
        Assert.Equal("legal-owner", options.LegalOwner);
        Assert.Equal("hosting-owner", options.PublicHostingOwner);
    }

    [Fact]
    public void Configuration_refuses_a_client_secret_value()
    {
        var configuration = Configuration(
            ("StoryForge:GoogleCalendar:Enabled", "true"),
            ("StoryForge:GoogleCalendar:ClientId", "client-id"),
            ("StoryForge:GoogleCalendar:ClientSecret", "must-not-be-read"),
            ("StoryForge:GoogleCalendar:RedirectUri", "http://127.0.0.1:5180/callback"));

        var error = Assert.Throws<ArgumentException>(
            () => CalendarGoogleOptions.FromConfiguration(configuration));

        Assert.Contains(
            CalendarGoogleOptions.ClientSecretEnvironmentVariable,
            error.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-be-read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Command_line_overrides_non_secret_configuration_values()
    {
        var configuration = Configuration(
            ("StoryForge:GoogleCalendar:Enabled", "true"),
            ("StoryForge:GoogleCalendar:ClientId", "config-client"),
            ("StoryForge:GoogleCalendar:RedirectUri", "http://127.0.0.1:5180/config"));

        var options = AppSetup.BindGoogleCalendarOptions(
            configuration,
            new CalendarGoogleOptions
            {
                ClientId = "cli-client",
                RedirectUri = "http://127.0.0.1:5180/cli",
            },
            clientSecret: "configured-secret");

        Assert.True(options.Enabled);
        Assert.Equal("cli-client", options.ClientId);
        Assert.Equal("http://127.0.0.1:5180/cli", options.RedirectUri);
        Assert.Equal("configured-secret", options.ClientSecret);
    }

    [Theory]
    [InlineData("StoryForge:GoogleCalendar:Enabled", "maybe")]
    [InlineData("StoryForge:GoogleCalendar:TwoWayEnabled", "yes")]
    public void Invalid_boolean_configuration_fails_closed(string key, string value)
    {
        var configuration = Configuration((key, value));

        Assert.Throws<ArgumentException>(
            () => CalendarGoogleOptions.FromConfiguration(configuration));
    }

    [Fact]
    public void Environment_section_and_secret_variable_bind_through_host_binder()
    {
        var names = new[]
        {
            "STORYFORGE__GOOGLECALENDAR__ENABLED",
            "STORYFORGE__GOOGLECALENDAR__CLIENTID",
            "STORYFORGE__GOOGLECALENDAR__REDIRECTURI",
            CalendarGoogleOptions.ClientSecretEnvironmentVariable,
        };
        var previous = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("STORYFORGE__GOOGLECALENDAR__ENABLED", "true");
            Environment.SetEnvironmentVariable("STORYFORGE__GOOGLECALENDAR__CLIENTID", "env-client");
            Environment.SetEnvironmentVariable(
                "STORYFORGE__GOOGLECALENDAR__REDIRECTURI",
                "https://app.example.test/calendar/callback");
            Environment.SetEnvironmentVariable(
                CalendarGoogleOptions.ClientSecretEnvironmentVariable,
                "env-secret");
            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .Build();

            var options = AppSetup.BindGoogleCalendarOptions(configuration);

            Assert.True(options.Enabled);
            Assert.False(options.TwoWayEnabled);
            Assert.Equal("env-client", options.ClientId);
            Assert.Equal("env-secret", options.ClientSecret);
            Assert.Equal("https://app.example.test/calendar/callback", options.RedirectUri);
        }
        finally
        {
            foreach (var (name, value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [Fact]
    public void Two_way_sync_requires_google_calendar_enablement()
    {
        var options = new CalendarGoogleOptions { TwoWayEnabled = true };

        var error = Assert.Throws<ArgumentException>(() => options.Validate());
        Assert.Contains("requires Google Calendar to be enabled", error.Message);
    }

    [Theory]
    [InlineData("", "sentinel-client-secret-42", "http://127.0.0.1:5180/callback")]
    [InlineData("client-id", "", "http://127.0.0.1:5180/callback")]
    [InlineData("client-id", "sentinel-client-secret-42", "")]
    [InlineData("client-id", "sentinel-client-secret-42", "http://example.test/callback")]
    public void Enabled_calendar_with_missing_or_invalid_prerequisites_fails_closed(
        string clientId,
        string clientSecret,
        string redirectUri)
    {
        var options = new CalendarGoogleOptions
        {
            Enabled = true,
            ClientId = clientId,
            ClientSecret = clientSecret,
            RedirectUri = redirectUri,
        };

        var error = Assert.Throws<ArgumentException>(() => options.Validate());
        Assert.DoesNotContain("sentinel-client-secret-42", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enabled_calendar_requires_https_oauth_endpoints()
    {
        var options = new CalendarGoogleOptions
        {
            Enabled = true,
            ClientId = "client-id",
            ClientSecret = "secret-value",
            RedirectUri = "http://127.0.0.1:5180/callback",
            TokenEndpoint = "http://oauth.example.test/token",
        };

        var error = Assert.Throws<ArgumentException>(() => options.Validate());
        Assert.DoesNotContain("secret-value", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_refuses_incomplete_google_calendar_configuration()
    {
        using var data = new TempDirectory();
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            GoogleCalendar = new CalendarGoogleOptions
            {
                Enabled = true,
                ClientId = "client-id",
                ClientSecret = "must-not-leak",
                RedirectUri = "",
            },
        };

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => new WebCommand().StartAsync(options));
        Assert.DoesNotContain("must-not-leak", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Command_line_parses_google_calendar_flags_and_refuses_secret()
    {
        var options = WebCommandOptions.Parse(
        [
            "--google-calendar",
            "--google-calendar-two-way",
            "--google-calendar-client-id",
            "cli-client",
            "--google-calendar-redirect-uri",
            "http://127.0.0.1:5180/callback",
        ]);

        Assert.True(options.GoogleCalendar.Enabled);
        Assert.True(options.GoogleCalendar.TwoWayEnabled);
        Assert.Equal("cli-client", options.GoogleCalendar.ClientId);
        Assert.Equal("http://127.0.0.1:5180/callback", options.GoogleCalendar.RedirectUri);
        Assert.Throws<ArgumentException>(
            () => WebCommandOptions.Parse(["--google-calendar-client-secret", "value"]));
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
