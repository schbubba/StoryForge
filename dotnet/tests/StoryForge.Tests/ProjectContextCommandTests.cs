using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectContextCommandTests
{
    [Fact]
    public async Task Prints_the_bundle_and_each_inclusion_reason()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}.json");
        try
        {
            await CreateProjectAsync(root);
            await File.WriteAllTextAsync(briefPath, BriefJson("Mara Vance"));
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync(
                "demo", "episode-one", briefPath, null, output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("project: demo", report, StringComparison.Ordinal);
            Assert.Contains("episode: episode-one", report, StringComparison.Ordinal);
            Assert.Contains("budget: ", report, StringComparison.Ordinal);
            Assert.Contains("characters: 2 (required 1)", report, StringComparison.Ordinal);
            Assert.Contains("locations: 1", report, StringComparison.Ordinal);
            Assert.Contains("canon: 1 (required 1)", report, StringComparison.Ordinal);
            Assert.Contains("included:", report, StringComparison.Ordinal);
            Assert.Contains(
                "character mara: required: named in the brief cast",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "character eli: supporting: related to Mara Vance",
                report,
                StringComparison.Ordinal);
            Assert.Contains("context: ok", report, StringComparison.Ordinal);
            Assert.Contains("Episode: episode-one (Episode One)", report, StringComparison.Ordinal);
            Assert.Contains("Mara Vance (mara)", report, StringComparison.Ordinal);
            Assert.Contains("Keep the ending quiet.", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Exits_three_when_a_required_cast_member_is_missing()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}.json");
        try
        {
            await CreateProjectAsync(root);
            await File.WriteAllTextAsync(briefPath, BriefJson("Ghost"));
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync(
                "demo", "episode-one", briefPath, null, output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("unresolved:", report, StringComparison.Ordinal);
            Assert.Contains(
                "character Ghost: named in the brief cast but not in the story bible",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "context: failed (1 unresolved required)",
                report,
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Rejects_a_budget_that_cannot_hold_required_context()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}.json");
        try
        {
            await CreateProjectAsync(root);
            await File.WriteAllTextAsync(briefPath, BriefJson("Mara Vance"));

            var exception = await Assert.ThrowsAsync<ContextBudgetExceededException>(
                () => NewCommand(root).ExecuteAsync(
                    "demo", "episode-one", briefPath, 1, TextWriter.Null));

            Assert.Equal(1, exception.MaxCharacters);
        }
        finally
        {
            DeleteRoot(root);
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Application_runs_project_context_end_to_end()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}.json");
        try
        {
            await CreateProjectAsync(root);
            await File.WriteAllTextAsync(briefPath, BriefJson("Mara Vance"));
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "project", "context", "--project", "demo",
                    "--episode", "episode-one", "--brief", briefPath,
                    "--max-characters", "1200", "--projects", root,
                },
                output,
                error);

            Assert.Equal(0, code);
            Assert.Contains("context: ok", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            DeleteRoot(root);
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Application_returns_three_when_required_context_exceeds_budget()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}.json");
        try
        {
            await CreateProjectAsync(root);
            await File.WriteAllTextAsync(briefPath, BriefJson("Mara Vance"));
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "project", "context", "--project", "demo",
                    "--episode", "episode-one", "--brief", briefPath,
                    "--max-characters", "1", "--projects", root,
                },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains(
                "Required episode context",
                error.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Rejects_an_unknown_episode()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}.json");
        try
        {
            await CreateProjectAsync(root);
            await File.WriteAllTextAsync(briefPath, BriefJson("Mara Vance"));

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => NewCommand(root).ExecuteAsync(
                    "demo", "missing", briefPath, null, TextWriter.Null));

            Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            File.Delete(briefPath);
        }
    }

    private static ProjectContextCommand NewCommand(string root) =>
        new(NewStore(root), new EpisodeContextAssembler());

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static async Task CreateProjectAsync(string root)
    {
        var store = NewStore(root);
        await store.CreateAsync("demo", "Demo");
        var hierarchy = new ProjectHierarchyCommand(
            store, new FixedTimeProvider(SampleData.Now));
        await hierarchy.CreateEpisodeAsync(
            "demo", "episode-one", "Episode One", null, null, TextWriter.Null);

        var mara = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("eli", "colleague") });
        var eli = Character.Create("eli", "Eli Ward", SampleData.Now);
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            characterIds: new[] { "mara" },
            changes: new[] { LocationChange.Create(SampleData.Now, "The window broke.") });
        var fact = CanonFact.Create(
                "mara-desk",
                "Mara worked eleven years on the night desk.",
                "Mara Vance",
                "episode-one:draft@2",
                SampleData.Now)
            .Decide(CanonFactStatus.Approved, SampleData.Now.AddHours(1));

        await store.SaveStoryBibleAsync(
            "demo",
            StoryBible.Create(new[] { mara, eli }, new[] { mill }, new[] { fact }));
    }

    private static string BriefJson(string castName) =>
        $$"""
        {
          "title": "Episode One",
          "premise": "Mara waits at the mill.",
          "constraints": ["Keep the ending quiet."],
          "cast": [{ "name": "{{castName}}", "role": "Lead" }]
        }
        """;

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-context-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
