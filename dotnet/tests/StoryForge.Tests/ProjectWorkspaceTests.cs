using StoryForge.App.Storage.Projects;
using StoryForge.Core.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectWorkspaceTests
{
    [Fact]
    public async Task Resolves_a_project_and_its_episode_with_a_project_drafts_directory()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await store.CreateAsync("demo", "Demo");
            var series = Series.Create("series-1", "Series One", SampleData.Now);
            var season = Season.Create("season-1", "series-1", "Season One", SampleData.Now);
            var episode = Episode.Create(
                "episode-1", "Episode One", "series-1", "season-1", SampleData.Now);
            var hierarchy = new ProjectHierarchy(
                stored.Project,
                new[] { series },
                new[] { season },
                new[] { episode });
            await store.SaveHierarchyAsync("demo", hierarchy);
            var resolver = new ProjectWorkspaceResolver(store);

            var workspace = await resolver.ResolveAsync(
                "demo", "episode-1", forWriting: true);

            Assert.Equal("demo", workspace.Project.Project.Id);
            Assert.Equal("episode-1", workspace.Episode!.Id);
            Assert.Single(workspace.Hierarchy.Series);
            Assert.Equal(
                Path.Combine(stored.Directory, "drafts"),
                workspace.DraftsDirectory);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Allows_a_project_level_draft_without_an_episode()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            var resolver = new ProjectWorkspaceResolver(store);

            var workspace = await resolver.ResolveAsync("demo", null, forWriting: false);

            Assert.Null(workspace.Episode);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unknown_episode_and_unknown_project()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            var resolver = new ProjectWorkspaceResolver(store);

            var episodeError = await Assert.ThrowsAsync<InvalidDataException>(
                () => resolver.ResolveAsync("demo", "missing", forWriting: false));
            Assert.Contains("does not exist", episodeError.Message, StringComparison.Ordinal);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => resolver.ResolveAsync("missing", null, forWriting: false));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-workspace-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
