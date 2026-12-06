using System.Globalization;
using StoryForge.App;
using StoryForge.App.Storage.Projects;

namespace StoryForge.Tests;

public sealed class ApplicationUsageTests
{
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
    }
}
