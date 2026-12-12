using StoryForge.App;

namespace StoryForge.Tests;

public sealed class WorkflowCommandTests
{
    [Fact]
    public async Task Validate_accepts_the_example_package()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await Application.RunAsync(
            ["workflow", "validate", "--workflows", Path.Combine(RepositoryRoot(), "workflows")],
            output,
            error);

        Assert.Equal(0, exitCode);
        Assert.Contains("example-story 1.0.0", output.ToString());
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task Validate_reports_a_bad_package()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-workflow-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "bad"));
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = await Application.RunAsync(
                ["workflow", "validate", "--workflows", root],
                output,
                error);

            Assert.Equal(3, exitCode);
            Assert.Contains("package.manifest-missing", error.ToString());
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(
                directory.FullName,
                "workflows",
                "example-story",
                "workflow.yaml")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Repository root was not found.");
    }
}
