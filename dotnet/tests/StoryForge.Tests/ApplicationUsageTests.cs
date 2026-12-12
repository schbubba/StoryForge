using System.Globalization;
using Microsoft.Extensions.Hosting;
using StoryForge.App;
using StoryForge.App.Storage.Projects;

namespace StoryForge.Tests;

public sealed class ApplicationUsageTests
{
    [Fact]
    public async Task Draft_with_an_unknown_project_fails_without_writing_a_record()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-app-{Guid.NewGuid():N}");
        var briefPath = Path.Combine(Path.GetTempPath(), $"storyforge-app-brief-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(
                briefPath,
                """{ "title": "Test", "premise": "A dispatcher waits." }""");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "draft", "--brief", briefPath, "--project", "missing", "--projects", root,
                },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("does not exist", error.ToString(), StringComparison.Ordinal);
            if (Directory.Exists(root))
            {
                Assert.Empty(Directory.EnumerateFiles(
                    root, "record.json", SearchOption.AllDirectories));
            }
        }
        finally
        {
            File.Delete(briefPath);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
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
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Help_describes_the_current_schema_and_hierarchy()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Application.RunAsync(new[] { "--help" }, output, error);

        var usage = output.ToString();
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, error.ToString());
        Assert.Contains(
            $"schema version {ProjectDatabase.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture)}",
            usage,
            StringComparison.Ordinal);
        Assert.Contains(
            "optional series, seasons and episodes hierarchy",
            usage,
            StringComparison.Ordinal);
        Assert.Contains("read-only v1", usage, StringComparison.Ordinal);
        Assert.Contains("project series create", usage, StringComparison.Ordinal);
        Assert.Contains("project tree", usage, StringComparison.Ordinal);
        Assert.Contains("project series move", usage, StringComparison.Ordinal);
        Assert.Contains(
            "graph --project <slug> [--artifact <artifact-id>",
            usage,
            StringComparison.Ordinal);
        Assert.Contains("--trace", usage, StringComparison.Ordinal);
        Assert.Contains("--inputs", usage, StringComparison.Ordinal);
        Assert.Contains("project graph backfill", usage, StringComparison.Ordinal);
        Assert.Contains("episode outline", usage, StringComparison.Ordinal);
        Assert.Contains("episode plan", usage, StringComparison.Ordinal);
        Assert.Contains("revision request", usage, StringComparison.Ordinal);
        Assert.Contains("revision rollback", usage, StringComparison.Ordinal);
        Assert.Contains("revision repair", usage, StringComparison.Ordinal);
        Assert.Contains("diff --project <slug> --artifact <artifact-id>", usage, StringComparison.Ordinal);
        Assert.Contains("field-level changes", usage, StringComparison.Ordinal);
    }
}
