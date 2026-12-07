using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class RevisionApplicationTests
{
    [Fact]
    public async Task Application_dispatches_revision_list_and_rejects_bad_arguments()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-revision-app-{Guid.NewGuid():N}");
        try
        {
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            await projects.CreateAsync("demo", "Demo");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[] { "revision", "list", "--project", "demo", "--projects", root },
                output,
                error);

            Assert.Equal(0, code);
            Assert.Equal(string.Empty, error.ToString());
            Assert.Contains("revisions=0", output.ToString(), StringComparison.Ordinal);

            var repairOutput = new StringWriter();
            var repairError = new StringWriter();
            var repairCode = await Application.RunAsync(
                new[] { "revision", "repair", "--project", "demo", "--projects", root },
                repairOutput,
                repairError);

            Assert.Equal(0, repairCode);
            Assert.Equal(string.Empty, repairError.ToString());
            Assert.Contains("repaired-requests=0", repairOutput.ToString(), StringComparison.Ordinal);

            var badOutput = new StringWriter();
            var badError = new StringWriter();
            var badCode = await Application.RunAsync(
                new[] { "revision", "request", "--project", "demo" },
                badOutput,
                badError);

            Assert.Equal(2, badCode);
            Assert.Contains("--artifact", badError.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
