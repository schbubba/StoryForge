using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectCharacterCommandTests
{
    [Fact]
    public async Task Creates_lists_shows_updates_and_deletes_a_character()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);

            var created = new StringWriter();
            Assert.Equal(
                0,
                await command.CreateAsync(
                    "demo",
                    "mara",
                    new CharacterEdit(
                        Name: "Mara Vance",
                        Appearance: "Tall, tired eyes.",
                        Voice: "Low and measured.",
                        Personality: "Patient with strangers.",
                        Background: "Eleven years on the night desk.",
                        Motivations: new[] { "Find the caller", "Keep the tape" },
                        Knowledge: new[] { "The switchboard routing table" }),
                    created));

            var createdText = created.ToString();
            Assert.Contains("project: demo", createdText, StringComparison.Ordinal);
            Assert.Contains("character: mara", createdText, StringComparison.Ordinal);
            Assert.Contains("name: Mara Vance", createdText, StringComparison.Ordinal);

            var list = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", list));
            var listText = list.ToString();
            Assert.Contains("count: 1", listText, StringComparison.Ordinal);
            Assert.Contains("id\tname\trelationships\tstates", listText, StringComparison.Ordinal);
            Assert.Contains("mara\tMara Vance\t0\t0", listText, StringComparison.Ordinal);

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", show));
            var showText = show.ToString();
            Assert.Contains("name: Mara Vance", showText, StringComparison.Ordinal);
            Assert.Contains("appearance: Tall, tired eyes.", showText, StringComparison.Ordinal);
            Assert.Contains("voice: Low and measured.", showText, StringComparison.Ordinal);
            Assert.Contains(
                "background: Eleven years on the night desk.",
                showText,
                StringComparison.Ordinal);
            Assert.Contains("motivations: 2", showText, StringComparison.Ordinal);
            Assert.Contains("  * Find the caller", showText, StringComparison.Ordinal);
            Assert.Contains("  * Keep the tape", showText, StringComparison.Ordinal);
            Assert.Contains("knowledge: 1", showText, StringComparison.Ordinal);
            Assert.Contains(
                "  * The switchboard routing table",
                showText,
                StringComparison.Ordinal);
            Assert.Contains("relationships: 0", showText, StringComparison.Ordinal);
            Assert.Contains("states: 0", showText, StringComparison.Ordinal);
            Assert.Contains(
                $"created: {SampleData.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}",
                showText,
                StringComparison.Ordinal);

            Assert.Equal(
                0,
                await command.UpdateAsync(
                    "demo",
                    "mara",
                    new CharacterEdit(
                        Name: "Mara V.",
                        Voice: string.Empty,
                        Motivations: new[] { "Find the caller" }),
                    TextWriter.Null));

            var after = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", after));
            var afterText = after.ToString();
            Assert.Contains("name: Mara V.", afterText, StringComparison.Ordinal);
            Assert.Contains("appearance: Tall, tired eyes.", afterText, StringComparison.Ordinal);
            Assert.Contains("voice: (none)", afterText, StringComparison.Ordinal);
            Assert.Contains("motivations: 1", afterText, StringComparison.Ordinal);
            Assert.Contains("  * Find the caller", afterText, StringComparison.Ordinal);
            Assert.DoesNotContain("Keep the tape", afterText, StringComparison.Ordinal);

            var deleted = new StringWriter();
            Assert.Equal(0, await command.DeleteAsync("demo", "mara", deleted));
            Assert.Contains(
                "relationships removed: 0",
                deleted.ToString(),
                StringComparison.Ordinal);

            var empty = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", empty));
            Assert.Contains("count: 0", empty.ToString(), StringComparison.Ordinal);

            var missing = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ShowAsync("demo", "mara", TextWriter.Null));
            Assert.Contains("does not exist", missing.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Updates_in_place_and_keeps_story_order_and_identity()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateAsync("demo", "mara", new CharacterEdit("Mara"), TextWriter.Null);
            await command.CreateAsync("demo", "ellis", new CharacterEdit("Ellis"), TextWriter.Null);

            // Both characters share one creation time, so id order would reverse
            // them; the stored position must keep Mara first.
            await command.UpdateAsync(
                "demo", "mara", new CharacterEdit(Name: "Mara Vance"), TextWriter.Null);

            var list = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", list));
            var text = list.ToString();
            Assert.True(
                text.IndexOf("mara\tMara Vance", StringComparison.Ordinal)
                < text.IndexOf("ellis\tEllis", StringComparison.Ordinal),
                "update did not preserve story order");

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", show));
            Assert.Contains(
                $"created: {SampleData.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}",
                show.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Shows_relationships_and_states_and_update_preserves_them()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await NewProjectAsync(root);
            var mara = Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                relationships: new[]
                {
                    CharacterRelationship.Create(
                        "ellis", "former partner", "They have not spoken."),
                    CharacterRelationship.Create("gil", "rival"),
                },
                states: new[]
                {
                    CharacterState.Create(
                        "episode-1",
                        sceneNumber: 2,
                        clothing: new[] { "Rain-soaked coat" },
                        injuries: new[] { "Bandaged left hand" },
                        temporaryKnowledge: new[] { "The caller knows her address" }),
                    CharacterState.Create("episode-0"),
                });
            var ellis = Character.Create("ellis", "Ellis", SampleData.Now);
            var gil = Character.Create("gil", "Gil", SampleData.Now);
            await store.SaveStoryBibleAsync(
                "demo", StoryBible.Create(new[] { mara, ellis, gil }));

            var command = NewCommand(root);
            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara", show));
            var text = show.ToString();
            Assert.Contains("relationships: 2", text, StringComparison.Ordinal);
            Assert.Contains(
                "  * ellis\tformer partner\tThey have not spoken.",
                text,
                StringComparison.Ordinal);
            Assert.Contains("  * gil\trival", text, StringComparison.Ordinal);
            Assert.Contains("states: 2", text, StringComparison.Ordinal);
            Assert.Contains(
                "  * episode-1\tscene 2\tclothing: 1, injuries: 1, knowledge: 1",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "  * episode-0\twhole episode\tclothing: 0, injuries: 0, knowledge: 0",
                text,
                StringComparison.Ordinal);

            Assert.Equal(
                0,
                await command.UpdateAsync(
                    "demo", "mara", new CharacterEdit(Name: "Mara Vance"), TextWriter.Null));

            var bible = await store.LoadStoryBibleAsync("demo");
            var updated = bible.GetCharacter("mara");
            Assert.Equal("Mara Vance", updated.Name);
            Assert.Equal(2, updated.Relationships.Count);
            Assert.Equal(2, updated.States.Count);
            Assert.Equal(
                new[] { "mara", "ellis", "gil" },
                bible.Characters.Select(item => item.Id));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Delete_removes_relationships_that_target_the_character()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await NewProjectAsync(root);
            var mara = Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                relationships: new[] { CharacterRelationship.Create("ellis", "former partner") });
            var ellis = Character.Create(
                "ellis",
                "Ellis",
                SampleData.Now,
                relationships: new[] { CharacterRelationship.Create("mara", "former partner") });
            await store.SaveStoryBibleAsync(
                "demo", StoryBible.Create(new[] { mara, ellis }));

            var output = new StringWriter();
            Assert.Equal(0, await NewCommand(root).DeleteAsync("demo", "mara", output));
            Assert.Contains(
                "relationships removed: 2",
                output.ToString(),
                StringComparison.Ordinal);

            var bible = await store.LoadStoryBibleAsync("demo");
            Assert.Null(bible.FindCharacter("mara"));
            Assert.Empty(bible.GetCharacter("ellis").Relationships);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_duplicate_id_and_a_duplicate_name()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateAsync(
                "demo", "mara", new CharacterEdit("Mara Vance"), TextWriter.Null);

            var duplicateId = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateAsync(
                    "demo", "mara", new CharacterEdit("Another Mara"), TextWriter.Null));
            Assert.Contains("already exists", duplicateId.Message, StringComparison.Ordinal);

            var duplicateName = await Assert.ThrowsAsync<ArgumentException>(
                () => command.CreateAsync(
                    "demo", "ellis", new CharacterEdit("mara vance"), TextWriter.Null));
            Assert.Contains("Character name", duplicateName.Message, StringComparison.Ordinal);

            var list = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", list));
            Assert.Contains("count: 1", list.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Creating_a_character_migrates_a_schema_4_project()
    {
        var root = NewRoot();
        try
        {
            await NewProjectAsync(root);
            await DowngradeToV4Async(root);
            var command = NewCommand(root);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ListAsync("demo", TextWriter.Null));

            Assert.Equal(
                0,
                await command.CreateAsync(
                    "demo", "mara", new CharacterEdit("Mara"), TextWriter.Null));

            var bible = await NewStore(root).LoadStoryBibleAsync("demo");
            Assert.Equal("Mara", bible.GetCharacter("mara").Name);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_runs_project_character_end_to_end()
    {
        var root = NewRoot();
        try
        {
            await NewProjectAsync(root);

            var created = new StringWriter();
            var createdError = new StringWriter();
            var createCode = await Application.RunAsync(
                new[]
                {
                    "project", "character", "create", "--project", "demo", "--id", "mara",
                    "--name", "Mara Vance", "--appearance", "Tall, tired eyes.",
                    "--motivation", "Find the caller", "--knowledge", "The routing table",
                    "--projects", root,
                },
                created,
                createdError);

            Assert.Equal(0, createCode);
            Assert.Contains("name: Mara Vance", created.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, createdError.ToString());

            var list = new StringWriter();
            Assert.Equal(
                0,
                await Application.RunAsync(
                    new[] { "project", "character", "list", "--project", "demo", "--projects", root },
                    list,
                    new StringWriter()));
            Assert.Contains("mara\tMara Vance\t0\t0", list.ToString(), StringComparison.Ordinal);

            var show = new StringWriter();
            Assert.Equal(
                0,
                await Application.RunAsync(
                    new[]
                    {
                        "project", "character", "show", "--project", "demo", "--id", "mara",
                        "--projects", root,
                    },
                    show,
                    new StringWriter()));
            Assert.Contains("motivations: 1", show.ToString(), StringComparison.Ordinal);
            Assert.Contains("knowledge: 1", show.ToString(), StringComparison.Ordinal);

            var updated = new StringWriter();
            Assert.Equal(
                0,
                await Application.RunAsync(
                    new[]
                    {
                        "project", "character", "update", "--project", "demo", "--id", "mara",
                        "--voice", "", "--projects", root,
                    },
                    updated,
                    new StringWriter()));
            Assert.Contains("name: Mara Vance", updated.ToString(), StringComparison.Ordinal);

            var afterUpdate = new StringWriter();
            await Application.RunAsync(
                new[]
                {
                    "project", "character", "show", "--project", "demo", "--id", "mara",
                    "--projects", root,
                },
                afterUpdate,
                new StringWriter());
            Assert.Contains("voice: (none)", afterUpdate.ToString(), StringComparison.Ordinal);

            var deleted = new StringWriter();
            Assert.Equal(
                0,
                await Application.RunAsync(
                    new[]
                    {
                        "project", "character", "delete", "--project", "demo", "--id", "mara",
                        "--projects", root,
                    },
                    deleted,
                    new StringWriter()));

            var empty = new StringWriter();
            await Application.RunAsync(
                new[] { "project", "character", "list", "--project", "demo", "--projects", root },
                empty,
                new StringWriter());
            Assert.Contains("count: 0", empty.ToString(), StringComparison.Ordinal);

            var missing = new StringWriter();
            var missingError = new StringWriter();
            var missingCode = await Application.RunAsync(
                new[]
                {
                    "project", "character", "show", "--project", "demo", "--id", "mara",
                    "--projects", root,
                },
                missing,
                missingError);

            Assert.Equal(3, missingCode);
            Assert.Contains("does not exist", missingError.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_reports_an_update_without_fields_as_a_usage_error()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Application.RunAsync(
            new[] { "project", "character", "update", "--project", "demo", "--id", "mara" },
            output,
            error);

        Assert.Equal(2, code);
        Assert.Contains("is required", error.ToString(), StringComparison.Ordinal);
    }

    private static ProjectCharacterCommand NewCommand(string root) =>
        new(NewStore(root), new FixedTimeProvider(SampleData.Now));

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static Task NewProjectAsync(string root) =>
        NewStore(root).CreateAsync("demo", "Demo");

    private static async Task DowngradeToV4Async(string root)
    {
        await using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(root, "demo", ProjectDatabase.FileName)};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TABLE canon_facts;
            DROP TABLE location_changes;
            DROP TABLE locations;
            DROP TABLE character_states;
            DROP TABLE character_relationships;
            DROP TABLE characters;
            DROP TABLE story_bible_meta;
            PRAGMA user_version = 4;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-character-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
