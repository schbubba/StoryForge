using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectCharacterRelationTests
{
    [Fact]
    public async Task Relates_replaces_and_unrelates_by_target_and_kind()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await CreateAsync(command, "mara", "Mara");
            await CreateAsync(command, "ellis", "Ellis");
            await CreateAsync(command, "gil", "Gil");

            var related = new StringWriter();
            Assert.Equal(
                0,
                await command.RelateAsync(
                    "demo",
                    "mara",
                    new CharacterRelationshipEdit(
                        "ellis", "former partner", "They have not spoken."),
                    related));
            Assert.Contains(
                "relationship: ellis\tformer partner",
                related.ToString(),
                StringComparison.Ordinal);

            await command.RelateAsync(
                "demo", "mara", new CharacterRelationshipEdit("gil", "rival"), TextWriter.Null);
            await command.RelateAsync(
                "demo",
                "mara",
                new CharacterRelationshipEdit("ellis", "former partner", "They spoke once."),
                TextWriter.Null);

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", show));
            var text = show.ToString();
            Assert.Contains("relationships: 2", text, StringComparison.Ordinal);
            Assert.Contains(
                "  * ellis\tformer partner\tThey spoke once.",
                text,
                StringComparison.Ordinal);
            Assert.DoesNotContain("They have not spoken.", text, StringComparison.Ordinal);
            Assert.Contains("  * gil\trival", text, StringComparison.Ordinal);
            Assert.True(
                text.IndexOf("ellis", StringComparison.Ordinal)
                < text.IndexOf("gil", StringComparison.Ordinal),
                "replacing a relationship moved it");

            // An omitted description keeps the stored one; an empty one clears it.
            await command.RelateAsync(
                "demo",
                "mara",
                new CharacterRelationshipEdit("ellis", "former partner"),
                TextWriter.Null);
            var kept = new StringWriter();
            await command.ShowAsync("demo", "mara", kept);
            Assert.Contains(
                "  * ellis\tformer partner\tThey spoke once.",
                kept.ToString(),
                StringComparison.Ordinal);

            await command.RelateAsync(
                "demo",
                "mara",
                new CharacterRelationshipEdit("ellis", "former partner", string.Empty),
                TextWriter.Null);
            var cleared = new StringWriter();
            await command.ShowAsync("demo", "mara", cleared);
            Assert.Contains(
                "  * ellis\tformer partner",
                cleared.ToString(),
                StringComparison.Ordinal);
            Assert.DoesNotContain("They spoke once.", cleared.ToString(), StringComparison.Ordinal);
            Assert.Contains("relationships: 2", cleared.ToString(), StringComparison.Ordinal);

            var unrelate = new StringWriter();
            Assert.Equal(
                0,
                await command.UnrelateAsync(
                    "demo",
                    "mara",
                    new CharacterRelationshipEdit("ellis", "former partner"),
                    unrelate));
            Assert.Contains(
                "removed: ellis\tformer partner",
                unrelate.ToString(),
                StringComparison.Ordinal);

            var missing = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.UnrelateAsync(
                    "demo",
                    "mara",
                    new CharacterRelationshipEdit("ellis", "former partner"),
                    TextWriter.Null));
            Assert.Contains("has no", missing.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_missing_or_self_relationship()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await CreateAsync(command, "mara", "Mara");

            var missing = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.RelateAsync(
                    "demo",
                    "mara",
                    new CharacterRelationshipEdit("nobody", "rival"),
                    TextWriter.Null));
            Assert.Contains("does not exist", missing.Message, StringComparison.Ordinal);

            var self = await Assert.ThrowsAsync<ArgumentException>(
                () => command.RelateAsync(
                    "demo",
                    "mara",
                    new CharacterRelationshipEdit("mara", "rival"),
                    TextWriter.Null));
            Assert.Contains("relate to itself", self.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Compares_relationship_kinds_ignoring_case()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await CreateAsync(command, "mara", "Mara");
            await CreateAsync(command, "ellis", "Ellis");

            await command.RelateAsync(
                "demo",
                "mara",
                new CharacterRelationshipEdit("ellis", "former partner", "They spoke once."),
                TextWriter.Null);
            await command.RelateAsync(
                "demo",
                "mara",
                new CharacterRelationshipEdit("ellis", "Former Partner"),
                TextWriter.Null);

            var show = new StringWriter();
            await command.ShowAsync("demo", "mara", show);
            Assert.Contains("relationships: 1", show.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "  * ellis\tformer partner\tThey spoke once.",
                show.ToString(),
                StringComparison.Ordinal);

            var unrelate = new StringWriter();
            Assert.Equal(
                0,
                await command.UnrelateAsync(
                    "demo",
                    "mara",
                    new CharacterRelationshipEdit("ellis", "FORMER PARTNER"),
                    unrelate));
            Assert.Contains(
                "removed: ellis\tformer partner",
                unrelate.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Shows_the_state_in_effect_for_an_episode_and_scene()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await CreateAsync(command, "mara", "Mara");
            await command.SetStateAsync(
                "demo",
                "mara",
                new CharacterStateEdit("episode-1", Clothing: new[] { "Night-desk uniform" }),
                TextWriter.Null);
            await command.SetStateAsync(
                "demo",
                "mara",
                new CharacterStateEdit("episode-1", 2, Injuries: new[] { "Bandaged left hand" }),
                TextWriter.Null);

            var exact = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", exact, "episode-1", 2));
            Assert.Contains("state: episode-1\tscene 2", exact.ToString(), StringComparison.Ordinal);
            Assert.Contains("origin: exact", exact.ToString(), StringComparison.Ordinal);
            Assert.Contains("  * Bandaged left hand", exact.ToString(), StringComparison.Ordinal);

            var inherited = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", inherited, "episode-1", 4));
            Assert.Contains(
                "origin: inherited from scene 2",
                inherited.ToString(),
                StringComparison.Ordinal);

            var whole = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", whole, "episode-1", 1));
            Assert.Contains("origin: whole episode", whole.ToString(), StringComparison.Ordinal);
            Assert.Contains("  * Night-desk uniform", whole.ToString(), StringComparison.Ordinal);

            var none = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", none, "episode-2", 1));
            Assert.Contains("state: none", none.ToString(), StringComparison.Ordinal);

            var stored = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", stored));
            Assert.DoesNotContain("origin:", stored.ToString(), StringComparison.Ordinal);
            Assert.Contains("states: 2", stored.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Sets_replaces_and_clears_episode_and_scene_state()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await CreateAsync(command, "mara", "Mara");

            var whole = new StringWriter();
            Assert.Equal(
                0,
                await command.SetStateAsync(
                    "demo",
                    "mara",
                    new CharacterStateEdit(
                        "episode-1", Clothing: new[] { "Night-desk uniform" }),
                    whole));
            Assert.Contains(
                "state: episode-1\twhole episode",
                whole.ToString(),
                StringComparison.Ordinal);

            Assert.Equal(
                0,
                await command.SetStateAsync(
                    "demo",
                    "mara",
                    new CharacterStateEdit(
                        "episode-1",
                        2,
                        Clothing: new[] { "Rain-soaked coat" },
                        Injuries: new[] { "Bandaged left hand" },
                        TemporaryKnowledge: new[] { "The caller knows her address" }),
                    TextWriter.Null));

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", show));
            var text = show.ToString();
            Assert.Contains("states: 2", text, StringComparison.Ordinal);
            Assert.Contains(
                "  * episode-1\twhole episode\tclothing: 1, injuries: 0, knowledge: 0",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "  * episode-1\tscene 2\tclothing: 1, injuries: 1, knowledge: 1",
                text,
                StringComparison.Ordinal);

            // Omitted lists keep the stored ones; an all-blank option clears its list.
            var replaced = new StringWriter();
            Assert.Equal(
                0,
                await command.SetStateAsync(
                    "demo",
                    "mara",
                    new CharacterStateEdit("episode-1", 2, Injuries: new[] { string.Empty }),
                    replaced));
            Assert.Contains("clothing: 1", replaced.ToString(), StringComparison.Ordinal);
            Assert.Contains("injuries: 0", replaced.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "temporary knowledge: 1",
                replaced.ToString(),
                StringComparison.Ordinal);

            var afterReplace = new StringWriter();
            await command.ShowAsync("demo", "mara", afterReplace);
            Assert.Contains(
                "  * episode-1\tscene 2\tclothing: 1, injuries: 0, knowledge: 1",
                afterReplace.ToString(),
                StringComparison.Ordinal);
            Assert.Contains("states: 2", afterReplace.ToString(), StringComparison.Ordinal);

            var cleared = new StringWriter();
            Assert.Equal(
                0,
                await command.ClearStateAsync(
                    "demo", "mara", new CharacterStateEdit("episode-1", 2), cleared));
            Assert.Contains(
                "removed: episode-1\tscene 2",
                cleared.ToString(),
                StringComparison.Ordinal);

            var afterClear = new StringWriter();
            await command.ShowAsync("demo", "mara", afterClear);
            Assert.Contains("states: 1", afterClear.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("scene 2", afterClear.ToString(), StringComparison.Ordinal);

            var missing = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ClearStateAsync(
                    "demo", "mara", new CharacterStateEdit("episode-1", 2), TextWriter.Null));
            Assert.Contains("has no state", missing.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_runs_relate_and_state_end_to_end()
    {
        var root = NewRoot();
        try
        {
            await NewProjectAsync(root);
            var command = NewCommand(root);
            await CreateAsync(command, "mara", "Mara");
            await CreateAsync(command, "ellis", "Ellis");

            var relate = await RunAsync(
                "project", "character", "relate", "--project", "demo", "--id", "mara",
                "--target", "ellis", "--kind", "former partner", "--description", "Eleven years.",
                "--projects", root);
            Assert.Equal(0, relate.Code);
            Assert.Contains(
                "relationship: ellis\tformer partner",
                relate.Output,
                StringComparison.Ordinal);

            var state = await RunAsync(
                "project", "character", "state", "set", "--project", "demo", "--id", "mara",
                "--episode", "episode-1", "--scene", "2", "--clothing", "Rain-soaked coat",
                "--injury", "Bandaged left hand",
                "--learned", "The caller knows her address", "--projects", root);
            Assert.Equal(0, state.Code);
            Assert.Contains("state: episode-1\tscene 2", state.Output, StringComparison.Ordinal);

            var show = await RunAsync(
                "project", "character", "show", "--project", "demo", "--id", "mara",
                "--projects", root);
            Assert.Contains(
                "  * ellis\tformer partner\tEleven years.",
                show.Output,
                StringComparison.Ordinal);
            Assert.Contains(
                "  * episode-1\tscene 2\tclothing: 1, injuries: 1, knowledge: 1",
                show.Output,
                StringComparison.Ordinal);

            var resolved = await RunAsync(
                "project", "character", "show", "--project", "demo", "--id", "mara",
                "--episode", "episode-1", "--scene", "2", "--projects", root);
            Assert.Equal(0, resolved.Code);
            Assert.Contains("origin: exact", resolved.Output, StringComparison.Ordinal);

            var reRelate = await RunAsync(
                "project", "character", "relate", "--project", "demo", "--id", "mara",
                "--target", "ellis", "--kind", "former partner", "--projects", root);
            Assert.Equal(0, reRelate.Code);
            var kept = await RunAsync(
                "project", "character", "show", "--project", "demo", "--id", "mara",
                "--projects", root);
            Assert.Contains(
                "  * ellis\tformer partner\tEleven years.",
                kept.Output,
                StringComparison.Ordinal);

            var clearDescription = await RunAsync(
                "project", "character", "relate", "--project", "demo", "--id", "mara",
                "--target", "ellis", "--kind", "former partner", "--description", "",
                "--projects", root);
            Assert.Equal(0, clearDescription.Code);
            var cleared = await RunAsync(
                "project", "character", "show", "--project", "demo", "--id", "mara",
                "--projects", root);
            Assert.DoesNotContain("Eleven years.", cleared.Output, StringComparison.Ordinal);
            Assert.Contains(
                "  * ellis\tformer partner",
                cleared.Output,
                StringComparison.Ordinal);

            var unrelate = await RunAsync(
                "project", "character", "unrelate", "--project", "demo", "--id", "mara",
                "--target", "ellis", "--kind", "former partner", "--projects", root);
            Assert.Equal(0, unrelate.Code);

            var clear = await RunAsync(
                "project", "character", "state", "clear", "--project", "demo", "--id", "mara",
                "--episode", "episode-1", "--scene", "2", "--projects", root);
            Assert.Equal(0, clear.Code);

            var emptied = await RunAsync(
                "project", "character", "show", "--project", "demo", "--id", "mara",
                "--projects", root);
            Assert.Contains("relationships: 0", emptied.Output, StringComparison.Ordinal);
            Assert.Contains("states: 0", emptied.Output, StringComparison.Ordinal);

            var missingEpisode = await RunAsync(
                "project", "character", "state", "set", "--project", "demo", "--id", "mara");
            Assert.Equal(2, missingEpisode.Code);
            Assert.Contains(
                "'--episode' is required",
                missingEpisode.Error,
                StringComparison.Ordinal);

            var missingTarget = await RunAsync(
                "project", "character", "relate", "--project", "demo", "--id", "mara",
                "--target", "nobody", "--kind", "rival", "--projects", root);
            Assert.Equal(3, missingTarget.Code);
            Assert.Contains("does not exist", missingTarget.Error, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static Task CreateAsync(ProjectCharacterCommand command, string id, string name) =>
        command.CreateAsync("demo", id, new CharacterEdit(name), TextWriter.Null);

    private static async Task<(int Code, string Output, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await Application.RunAsync(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static ProjectCharacterCommand NewCommand(string root) =>
        new(NewStore(root), new FixedTimeProvider(SampleData.Now));

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static Task NewProjectAsync(string root) =>
        NewStore(root).CreateAsync("demo", "Demo");

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-relation-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
