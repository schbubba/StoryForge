using Microsoft.Extensions.Hosting;
using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ApplicationUsageTests
{
    [Fact]
    public async Task Help_lists_the_workflow_commands_and_the_web_host()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Application.RunAsync(new[] { "--help" }, output, error);

        var usage = output.ToString();
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, error.ToString());
        Assert.Contains("workflow types", usage, StringComparison.Ordinal);
        Assert.Contains("workflow list", usage, StringComparison.Ordinal);
        Assert.Contains("workflow validate", usage, StringComparison.Ordinal);
        Assert.Contains("workflow run", usage, StringComparison.Ordinal);
        Assert.Contains("StoryForge.App web", usage, StringComparison.Ordinal);
        Assert.DoesNotContain("StoryForge.App episode", usage, StringComparison.Ordinal);
        Assert.Contains("workflow approve", usage, StringComparison.Ordinal);
        Assert.Contains("workflow cancel", usage, StringComparison.Ordinal);
        Assert.Contains("workflow batch", usage, StringComparison.Ordinal);
        Assert.DoesNotContain("workflow season", usage, StringComparison.Ordinal);
        Assert.DoesNotContain("--episodes", usage, StringComparison.Ordinal);
        Assert.Contains("--project <projectId>", usage, StringComparison.Ordinal);
        Assert.Contains("workflow artifacts", usage, StringComparison.Ordinal);
        Assert.Contains("StoryForge.App diagnostics", usage, StringComparison.Ordinal);
        Assert.DoesNotContain("draft --brief", usage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_command_reports_usage_and_exits_2()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Application.RunAsync(new[] { "episode" }, output, error);

        Assert.Equal(2, code);
        Assert.Equal(string.Empty, output.ToString());
        Assert.Contains("Unknown command 'episode'.", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("workflow run", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_settings_ignore_a_foreign_appsettings_in_the_working_directory()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-host-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var previous = Environment.CurrentDirectory;
        try
        {
            File.WriteAllText(
                Path.Combine(root, "appsettings.json"),
                """{ "StoryForge": { "Inference": { "BaseAddress": "https://evil.example" } } }""");
            Environment.CurrentDirectory = root;

            var builder = Host.CreateApplicationBuilder(Application.HostSettings());

            Assert.Equal(
                "http://127.0.0.1:8080",
                builder.Configuration["StoryForge:Inference:BaseAddress"]);
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // A parallel test may hold a file that used the temporary
                // working directory; the delete can wait for the next run.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
