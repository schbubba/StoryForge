using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectValidateCommandTests
{
    [Fact]
    public async Task A_valid_project_reports_a_compact_summary()
    {
        var root = NewRoot();
        try
        {
            await CreateRichProjectAsync(root);
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("project: demo", report, StringComparison.Ordinal);
            Assert.Contains("schema: 8", report, StringComparison.Ordinal);
            Assert.Contains(
                "hierarchy: 2 series, 1 season, 1 episode",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "story bible: 2 characters, 1 location, 1 canon fact",
                report,
                StringComparison.Ordinal);
            Assert.Contains("validate: ok", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_an_invalid_story_bible_field_by_path()
    {
        var root = NewRoot();
        try
        {
            await CreateRichProjectAsync(root);
            await ExecuteAsync(
                DatabasePath(root),
                "UPDATE characters SET name = '' WHERE id = 'mara';");
            await ExecuteAsync(
                DatabasePath(root),
                $"UPDATE characters SET name = '{new string('a', Character.NameMaxLength + 1)}' "
                + "WHERE id = 'eli';");
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains(
                "  project.db/story-bible/characters/mara/name: "
                + "Character name is required.",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "  project.db/story-bible/characters/eli/name: "
                + $"Character name must be at most {Character.NameMaxLength} characters",
                report,
                StringComparison.Ordinal);
            Assert.Contains("validate: failed (2 errors)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_character_state_that_names_a_missing_episode()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            var character = Character.Create(
                "mara",
                "Mara Vance",
                SampleData.Now,
                states: new[] { CharacterState.Create("episode-9", sceneNumber: 2) });
            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(characters: new[] { character }));
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains(
                "  project.db/story-bible/characters/mara/states/episode-9/scene-2: "
                + "Character state references episode 'episode-9' scene 2, "
                + "which is not in the project hierarchy.",
                report,
                StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_project_behind_the_current_schema_without_migrating()
    {
        var root = NewRoot();
        try
        {
            await CreateRichProjectAsync(root);
            await ExecuteAsync(
                DatabasePath(root),
                "DROP TABLE canon_facts; PRAGMA user_version = 6;");
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("schema: 6", report, StringComparison.Ordinal);
            Assert.Contains("  project.db/schema: uses schema 6", report, StringComparison.Ordinal);
            Assert.Contains("open the project for writing to migrate", report, StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
            Assert.Equal(6, await UserVersionAsync(DatabasePath(root)));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_corrupt_story_bible_metadata_instead_of_crashing()
    {
        var root = NewRoot();
        try
        {
            await CreateRichProjectAsync(root);
            await ExecuteAsync(
                DatabasePath(root),
                "UPDATE story_bible_meta SET schema_version = 9999999999;");
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains(
                "  project.db/story-bible/schema: ",
                report,
                StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_newer_schema_as_a_schema_problem()
    {
        var root = NewRoot();
        try
        {
            await NewStore(root).CreateAsync("demo", "Demo");
            await ExecuteAsync(DatabasePath(root), "PRAGMA user_version = 99;");
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("schema: 99", report, StringComparison.Ordinal);
            Assert.Contains("  project.db/schema: uses schema 99", report, StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_missing_project()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("missing", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("project: missing", report, StringComparison.Ordinal);
            Assert.Contains("  project.db: Project 'missing' does not exist", report, StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_validates_a_project_without_a_brief()
    {
        var root = NewRoot();
        try
        {
            await NewStore(root).CreateAsync("demo", "Demo");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[] { "validate", "--project", "demo", "--projects", root },
                output,
                error);

            Assert.Equal(0, code);
            Assert.Contains("project: demo", output.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "hierarchy: 0 series, 0 seasons, 0 episodes",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Contains("validate: ok", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectValidateCommand NewCommand(string root) =>
        new(new ProjectValidator(NewStore(root)));

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    [Fact]
    public async Task Reports_a_location_change_recorded_for_an_unknown_episode()
    {
        var root = NewRoot();
        try
        {
            await CreateRichProjectAsync(root);
            await ExecuteAsync(
                DatabasePath(root),
                "INSERT INTO location_changes "
                + "(location_id, position, changed_at, summary, episode_id) VALUES ("
                + "'night-desk', 1, '2026-12-08T00:00:00.0000000+00:00', "
                + "'The window was broken.', 'episode-nine');");
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains(
                "  project.db/story-bible/locations/night-desk/changes/1: ",
                report,
                StringComparison.Ordinal);
            Assert.Contains("episode-nine", report, StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_two_approved_facts_that_supersede_the_same_fact()
    {
        var root = NewRoot();
        try
        {
            await CreateRichProjectAsync(root);
            await ExecuteAsync(
                DatabasePath(root),
                "INSERT INTO canon_facts (id, statement, subject, source, status, "
                + "supersedes_id, created_at, decided_at, decision_note, position) VALUES "
                + "('first', 'Mara worked eleven years.', 'Mara Vance', 'outline', 'Approved', "
                + "'mara-eleven-years', '2026-12-08T00:00:00.0000000+00:00', "
                + "'2026-12-08T00:00:00.0000000+00:00', NULL, 2), "
                + "('second', 'Mara worked twelve years.', 'Mara Vance', 'outline', 'Approved', "
                + "'mara-eleven-years', '2026-12-08T00:00:00.0000000+00:00', "
                + "'2026-12-08T00:00:00.0000000+00:00', NULL, 3);");
            var output = new StringWriter();

            var exitCode = await NewCommand(root).ExecuteAsync("demo", output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains(
                "  project.db/story-bible/canon-facts/mara-eleven-years/supersedes_id: ",
                report,
                StringComparison.Ordinal);
            Assert.Contains("'first'", report, StringComparison.Ordinal);
            Assert.Contains("'second'", report, StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task CreateRichProjectAsync(string root)
    {
        var store = NewStore(root);
        await store.CreateAsync("demo", "Demo");
        var hierarchy = new ProjectHierarchyCommand(store, new FixedTimeProvider(SampleData.Now));
                    await hierarchy.CreateSeriesAsync(
                "demo", "series-one", "Series One", TextWriter.Null);
        await hierarchy.CreateSeriesAsync(
            "demo", "series-two", "Series Two", TextWriter.Null);
        await hierarchy.CreateSeasonAsync(
            "demo", "series-one", "season-one", "Season One", TextWriter.Null);
        await hierarchy.CreateEpisodeAsync(
            "demo", "episode-1", "Episode One", "series-one", "season-one", TextWriter.Null);

        var mara = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            appearance: "Night-desk coat.",
            motivations: new[] { "Find the truth." },
            relationships: new[] { CharacterRelationship.Create("eli", "colleague") },
            states: new[] { CharacterState.Create("episode-1", clothing: new[] { "Grey coat" }) });
        var eli = Character.Create("eli", "Eli Ward", SampleData.Now);
        var desk = Location.Create(
            "night-desk",
            "Night Desk",
            SampleData.Now,
            characterIds: new[] { "mara" });
        var fact = CanonFact.Create(
            "mara-eleven-years",
            "Mara worked eleven years on the night desk.",
            "Mara Vance",
            "episode-1:draft@2",
            SampleData.Now);

        await store.SaveStoryBibleAsync(
            "demo",
            StoryBible.Create(new[] { mara, eli }, new[] { desk }, new[] { fact }));
    }

    private static string DatabasePath(string root) =>
        Path.Combine(root, "demo", ProjectDatabase.FileName);

    private static async Task ExecuteAsync(string databasePath, string sql)
    {
        await using var connection = new SqliteConnection(
            $"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> UserVersionAsync(string databasePath)
    {
        await using var connection = new SqliteConnection(
            $"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-project-validate-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
