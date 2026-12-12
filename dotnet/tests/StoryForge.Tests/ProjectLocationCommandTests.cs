using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectLocationCommandTests
{
    [Fact]
    public async Task Creates_lists_shows_updates_and_deletes_a_location()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await SaveCharactersAsync(root, Character.Create("mara", "Mara", SampleData.Now));

            var created = new StringWriter();
            Assert.Equal(
                0,
                await command.CreateAsync(
                    "demo",
                    "mill",
                    new LocationEdit(
                        Name: "The Mill",
                        Description: "A stone mill on the river.",
                        Layout: "Two floors and a loft.",
                        Atmosphere: "Damp and quiet.",
                        Props: new[] { "Rope", "Lantern" },
                        Conditions: new[] { "Flooded cellar" },
                        CharacterIds: new[] { "mara" }),
                    created));
            Assert.Contains("location: mill", created.ToString(), StringComparison.Ordinal);
            Assert.Contains("name: The Mill", created.ToString(), StringComparison.Ordinal);

            var list = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", list));
            Assert.Contains("count: 1", list.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "id\tname\tprops\tconditions\tcharacters\tchanges",
                list.ToString(),
                StringComparison.Ordinal);
            Assert.Contains(
                "mill\tThe Mill\t2\t1\t1\t0",
                list.ToString(),
                StringComparison.Ordinal);

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mill", show));
            var showText = show.ToString();
            Assert.Contains(
                $"created: {SampleData.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}",
                showText,
                StringComparison.Ordinal);
            Assert.Contains(
                "description: A stone mill on the river.",
                showText,
                StringComparison.Ordinal);
            Assert.Contains("layout: Two floors and a loft.", showText, StringComparison.Ordinal);
            Assert.Contains("atmosphere: Damp and quiet.", showText, StringComparison.Ordinal);
            Assert.Contains("props: 2", showText, StringComparison.Ordinal);
            Assert.Contains("  * Rope", showText, StringComparison.Ordinal);
            Assert.Contains("conditions: 1", showText, StringComparison.Ordinal);
            Assert.Contains("  * Flooded cellar", showText, StringComparison.Ordinal);
            Assert.Contains("characters: 1", showText, StringComparison.Ordinal);
            Assert.Contains("  * mara", showText, StringComparison.Ordinal);
            Assert.Contains("changes: 0", showText, StringComparison.Ordinal);

            Assert.Equal(
                0,
                await command.UpdateAsync(
                    "demo",
                    "mill",
                    new LocationEdit(Name: "The Old Mill", Description: string.Empty),
                    TextWriter.Null));

            var after = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mill", after));
            var afterText = after.ToString();
            Assert.Contains("name: The Old Mill", afterText, StringComparison.Ordinal);
            Assert.Contains("description: (none)", afterText, StringComparison.Ordinal);
            Assert.Contains("layout: Two floors and a loft.", afterText, StringComparison.Ordinal);
            Assert.Contains("props: 2", afterText, StringComparison.Ordinal);

            var deleted = new StringWriter();
            Assert.Equal(0, await command.DeleteAsync("demo", "mill", deleted));
            Assert.Contains("removed: mill", deleted.ToString(), StringComparison.Ordinal);
            Assert.Null((await NewStore(root).LoadStoryBibleAsync("demo")).FindLocation("mill"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Records_a_change_without_rewriting_the_original_description()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateAsync(
                "demo",
                "mill",
                new LocationEdit(
                    Name: "The Mill",
                    Description: "A stone mill on the river.",
                    Props: new[] { "Rope" }),
                TextWriter.Null);

            var changed = new StringWriter();
            Assert.Equal(
                0,
                await command.ChangeAsync(
                    "demo",
                    "mill",
                    "The east window was broken",
                    episodeId: null,
                    changed));
            var changedText = changed.ToString();
            Assert.Contains(
                $"summary: The east window was broken",
                changedText,
                StringComparison.Ordinal);
            Assert.Contains("changes: 1", changedText, StringComparison.Ordinal);

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mill", show));
            var text = show.ToString();
            Assert.Contains(
                "description: A stone mill on the river.",
                text,
                StringComparison.Ordinal);
            Assert.Contains("props: 1", text, StringComparison.Ordinal);
            Assert.Contains("changes: 1", text, StringComparison.Ordinal);
            Assert.Contains("The east window was broken", text, StringComparison.Ordinal);

            await command.ChangeAsync(
                "demo", "mill", "The rope was replaced", episodeId: null, TextWriter.Null);
            var reloaded = new StringWriter();
            await command.ShowAsync("demo", "mill", reloaded);
            Assert.Contains("changes: 2", reloaded.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "description: A stone mill on the river.",
                reloaded.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unknown_character_without_writing_the_location()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateAsync(
                    "demo",
                    "mill",
                    new LocationEdit(Name: "The Mill", CharacterIds: new[] { "missing" }),
                    TextWriter.Null));

            Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
            Assert.Null((await NewStore(root).LoadStoryBibleAsync("demo")).FindLocation("mill"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_duplicate_location_id()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateAsync(
                "demo", "mill", new LocationEdit(Name: "The Mill"), TextWriter.Null);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateAsync(
                    "demo", "mill", new LocationEdit(Name: "The Other Mill"), TextWriter.Null));

            Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Records_the_episode_a_change_belongs_to()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var command = NewCommand(root);
            await store.CreateAsync("demo", "Demo");
            await store.SaveHierarchyAsync(
                "demo",
                new ProjectHierarchy(
                    Project.Create("demo", "Demo", SampleData.Now),
                    Array.Empty<Series>(),
                    Array.Empty<Season>(),
                    new[]
                    {
                        Episode.Create(
                            "episode-one", "Episode One", null, null, SampleData.Now, 1),
                    }));
            await command.CreateAsync(
                "demo", "mill", new LocationEdit(Name: "The Mill"), TextWriter.Null);

            var changed = new StringWriter();
            Assert.Equal(
                0,
                await command.ChangeAsync(
                    "demo",
                    "mill",
                    "The east window was broken",
                    "episode-one",
                    changed));
            Assert.Contains("episode: episode-one", changed.ToString(), StringComparison.Ordinal);

            var bible = await store.LoadStoryBibleAsync("demo");
            Assert.Equal(
                "episode-one", bible.Locations.Single().Changes.Single().EpisodeId);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ChangeAsync(
                    "demo", "mill", "The loft burned", "episode-nine", TextWriter.Null));
            Assert.Contains("episode-nine", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_reports_a_change_without_a_summary_as_a_usage_error()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Application.RunAsync(
            new[] { "project", "location", "change", "--project", "demo", "--id", "mill" },
            output,
            error);

        Assert.Equal(2, code);
        Assert.Contains("'--summary' is required", error.ToString(), StringComparison.Ordinal);
    }

    private static ProjectLocationCommand NewCommand(string root) =>
        new(NewStore(root), new FixedTimeProvider(SampleData.Now));

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static Task NewProjectAsync(string root) =>
        NewStore(root).CreateAsync("demo", "Demo");

    private static Task SaveCharactersAsync(string root, params Character[] characters) =>
        NewStore(root).SaveStoryBibleAsync("demo", StoryBible.Create(characters));

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-location-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
