using Microsoft.Data.Sqlite;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class SqliteProjectStoreTests
{
    [Fact]
    public async Task Creates_a_project_directory_and_database()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);

            var stored = await store.CreateAsync("demo", "Demo");

            Assert.Equal(Path.Combine(root, "demo"), stored.Directory);
            Assert.True(File.Exists(stored.DatabasePath));
            Assert.Equal(ProjectDatabase.CurrentSchemaVersion, stored.SchemaVersion);
            Assert.Equal("demo", stored.Project.Id);
            Assert.Equal("Demo", stored.Project.Title);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Opens_the_project_it_created()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");

            var opened = await store.OpenAsync("demo");

            Assert.Equal("demo", opened.Project.Id);
            Assert.Equal("Demo", opened.Project.Title);
            Assert.Equal(Path.Combine(root, "demo"), opened.Directory);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Round_trips_a_project_hierarchy()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await store.CreateAsync("demo", "Demo");
            var hierarchy = new ProjectHierarchy(
                stored.Project,
                new[] { Series.Create("s1", "Series One", SampleData.Now) },
                new[] { Season.Create("season-1", "s1", "Season One", SampleData.Now) },
                new[]
                {
                    Episode.Create("e-project", "Standalone", null, null, SampleData.Now),
                    Episode.Create(
                        "e-season", "Season episode", "s1", "season-1", SampleData.Now),
                });

            await store.SaveHierarchyAsync("demo", hierarchy);
            var loaded = await store.LoadHierarchyAsync("demo");

            Assert.Equal("demo", loaded.Project.Id);
            Assert.Equal("s1", Assert.Single(loaded.Series).Id);
            Assert.Equal("season-1", Assert.Single(loaded.Seasons).Id);
            Assert.Equal(2, loaded.Episodes.Count);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Round_trips_a_story_bible_with_relationships_and_temporary_state()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            Assert.Empty((await store.LoadStoryBibleAsync("demo")).Characters);

            var mara = Character.Create(
                "mara",
                "Mara Vance",
                SampleData.Now,
                appearance: "Tall, tired eyes.",
                voice: "Low and measured.",
                personality: "Patient with strangers.",
                background: "Eleven years on the night desk.",
                motivations: new[] { "Find the caller", "Keep the tape" },
                knowledge: new[] { "The switchboard routing table" },
                relationships: new[]
                {
                    CharacterRelationship.Create(
                        "ellis",
                        "former partner",
                        "They have not spoken in eleven years."),
                },
                states: new[]
                {
                    CharacterState.Create(
                        "episode-1",
                        clothing: new[] { "Night-desk uniform" }),
                    CharacterState.Create(
                        "episode-1",
                        sceneNumber: 2,
                        clothing: new[] { "Rain-soaked coat" },
                        injuries: new[] { "Bandaged left hand" },
                        temporaryKnowledge: new[]
                        {
                            "The caller knows her old address",
                        }),
                });
            var ellis = Character.Create(
                "ellis",
                "Ellis Mori",
                SampleData.Now,
                personality: "Careful with silence.",
                knowledge: new[] { "Mara kept the tape" });
            var bible = StoryBible.Create(new[] { mara, ellis });

            await store.SaveStoryBibleAsync("demo", bible);
            var loaded = await store.LoadStoryBibleAsync("demo");

            // Both characters share created_at, so id order would reverse them.
            Assert.Equal(new[] { "mara", "ellis" }, loaded.Characters.Select(c => c.Id));
            var loadedMara = loaded.GetCharacter("mara");
            Assert.Equal("Mara Vance", loadedMara.Name);
            Assert.Equal("Tall, tired eyes.", loadedMara.Appearance);
            Assert.Equal("Low and measured.", loadedMara.Voice);
            Assert.Equal("Patient with strangers.", loadedMara.Personality);
            Assert.Equal("Eleven years on the night desk.", loadedMara.Background);
            Assert.Equal(
                new[] { "Find the caller", "Keep the tape" },
                loadedMara.Motivations);
            Assert.Equal(
                new[] { "The switchboard routing table" },
                loadedMara.Knowledge);
            var relationship = Assert.Single(loadedMara.Relationships);
            Assert.Equal("ellis", relationship.TargetCharacterId);
            Assert.Equal("former partner", relationship.Kind);
            Assert.Equal(
                "They have not spoken in eleven years.",
                relationship.Description);
            Assert.Equal(2, loadedMara.States.Count);
            var sceneState = Assert.Single(
                loadedMara.States, state => state.SceneNumber == 2);
            Assert.Equal(new[] { "Rain-soaked coat" }, sceneState.Clothing);
            Assert.Equal(new[] { "Bandaged left hand" }, sceneState.Injuries);
            Assert.Equal(
                new[] { "The caller knows her old address" },
                sceneState.TemporaryKnowledge);
            Assert.Equal(
                new int?[] { null, 2 },
                loadedMara.States.Select(state => state.SceneNumber));
            Assert.Contains(
                loadedMara.States,
                state => state.SceneNumber is null
                    && state.Clothing.Single() == "Night-desk uniform");
            Assert.Equal(
                new[] { "Mara kept the tape" },
                loaded.GetCharacter("ellis").Knowledge);

            await store.SaveStoryBibleAsync("demo", StoryBible.Create(new[] { ellis }));
            var replaced = await store.LoadStoryBibleAsync("demo");

            Assert.Single(replaced.Characters);
            Assert.Null(replaced.FindCharacter("mara"));
            Assert.Empty(replaced.GetCharacter("ellis").Relationships);
            Assert.Empty(replaced.GetCharacter("ellis").States);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Round_trips_a_location_with_props_and_a_change_history()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            var mara = Character.Create("mara", "Mara", SampleData.Now);
            var mill = Location.Create(
                "mill",
                "The Mill",
                SampleData.Now,
                description: "A stone mill on the river.",
                layout: "Two floors and a loft.",
                atmosphere: "Damp and quiet.",
                props: new[] { "Rope", "Lantern" },
                conditions: new[] { "Flooded cellar" },
                characterIds: new[] { "mara" },
                changes: new[]
                {
                    LocationChange.Create(
                        SampleData.Now.AddHours(1),
                        "The east window was broken"),
                    LocationChange.Create(SampleData.Now.AddHours(2), "The rope was replaced"),
                });

            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(new[] { mara }, new[] { mill }));
            var loaded = await store.LoadStoryBibleAsync("demo");

            var place = loaded.GetLocation("mill");
            Assert.Equal("The Mill", place.Name);
            Assert.Equal("A stone mill on the river.", place.Description);
            Assert.Equal("Two floors and a loft.", place.Layout);
            Assert.Equal("Damp and quiet.", place.Atmosphere);
            Assert.Equal(new[] { "Rope", "Lantern" }, place.Props);
            Assert.Equal(new[] { "Flooded cellar" }, place.Conditions);
            Assert.Equal(new[] { "mara" }, place.CharacterIds);
            Assert.Equal(
                new[] { "The east window was broken", "The rope was replaced" },
                place.Changes.Select(change => change.Summary));
            Assert.Equal(SampleData.Now.AddHours(2), place.Changes[1].ChangedAt);

            await store.SaveStoryBibleAsync("demo", StoryBible.Create(new[] { mara }));
            Assert.Empty((await store.LoadStoryBibleAsync("demo")).Locations);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Round_trips_canon_facts_with_a_decision_and_supersede_link()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            var approved = CanonFact
                .Create(
                    "mara-desk",
                    "Mara worked the night desk.",
                    "Mara",
                    "outline",
                    SampleData.Now)
                .Decide(
                    CanonFactStatus.Approved,
                    SampleData.Now.AddHours(1),
                    "Matches the outline.");
            var superseding = CanonFact.Create(
                "mara-desk-v2",
                "Mara worked eleven years on the night desk.",
                "Mara",
                "episode-1:draft@2",
                SampleData.Now.AddHours(2),
                "mara-desk");

            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(canonFacts: new[] { approved, superseding }));
            var loaded = await store.LoadStoryBibleAsync("demo");

            Assert.Equal(
                new[] { "mara-desk", "mara-desk-v2" },
                loaded.CanonFacts.Select(fact => fact.Id));
            var first = loaded.GetCanonFact("mara-desk");
            Assert.Equal(CanonFactStatus.Approved, first.Status);
            Assert.Equal(SampleData.Now.AddHours(1), first.DecidedAt);
            Assert.Equal("Matches the outline.", first.DecisionNote);
            var second = loaded.GetCanonFact("mara-desk-v2");
            Assert.Equal(CanonFactStatus.Proposed, second.Status);
            Assert.Equal("mara-desk", second.SupersedesId);
            Assert.Equal(
                "episode-1:draft@2",
                second.Source);

            await store.SaveStoryBibleAsync("demo", StoryBible.Empty);
            Assert.Empty((await store.LoadStoryBibleAsync("demo")).CanonFacts);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_v1_and_migrates_it_when_opened_for_writing()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV1DatabaseAsync(root, project);

            var opened = await store.OpenReadOnlyAsync("demo");
            Assert.Equal(1, opened.SchemaVersion);
            Assert.Equal("demo", opened.Project.Id);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadHierarchyAsync("demo"));

            var migrated = await store.OpenAsync("demo");
            Assert.Equal(ProjectDatabase.CurrentSchemaVersion, migrated.SchemaVersion);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Loads_a_v1_hierarchy_for_writing_after_migration()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV1DatabaseAsync(root, project);

            var hierarchy = await store.LoadHierarchyForWritingAsync("demo");

            Assert.Empty(hierarchy.Series);
            Assert.Equal(
                ProjectDatabase.CurrentSchemaVersion,
                (await store.OpenReadOnlyAsync("demo")).SchemaVersion);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_existing_project_id_without_changing_it()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "First");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.CreateAsync("demo", "Second"));

            Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
            Assert.Equal("First", (await store.OpenAsync("demo")).Project.Title);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_missing_project()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.OpenAsync("missing"));

            Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("Demo")]
    public async Task Rejects_an_invalid_project_id_before_touching_disk(string id)
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);

            await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync(id, "Title"));
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Leaves_no_temporary_directory_when_the_projects_root_is_a_file()
    {
        var root = NewRoot();
        try
        {
            await File.WriteAllTextAsync(root, "not a directory");
            var store = NewStore(root);

            await Assert.ThrowsAnyAsync<IOException>(() => store.CreateAsync("demo", "Demo"));

            Assert.True(File.Exists(root));
        }
        finally
        {
            if (File.Exists(root))
            {
                File.Delete(root);
            }
        }
    }

    private static async Task CreateV1DatabaseAsync(string root, Project project)
    {
        var directory = Path.Combine(root, project.Id);
        Directory.CreateDirectory(directory);
        var database = new ProjectDatabase(directory);
        await using var connection = new SqliteConnection(
            $"Data Source={database.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE projects (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL
            ) STRICT;
            INSERT INTO projects (id, title, created_at)
            VALUES ('{project.Id}', '{project.Title}', '{project.CreatedAt:O}');
            PRAGMA user_version = 1;
            """;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Loads_a_v4_story_bible_for_writing_after_migration()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await store.CreateAsync("demo", "Demo");
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={Path.Combine(root, "demo", ProjectDatabase.FileName)};Pooling=False"))
            {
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

            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadStoryBibleAsync("demo"));

            Assert.Empty((await store.LoadStoryBibleForWritingAsync("demo")).Characters);
            Assert.Equal(ProjectDatabase.CurrentSchemaVersion, (await store.OpenAsync("demo")).SchemaVersion);
            Assert.Empty((await store.LoadStoryBibleAsync("demo")).Characters);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Ignores_a_stale_staging_directory_when_listing()
    {
        // Creation stages into .tmp-<guid> and renames; a kill in between leaves
        // an initialized database there.
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var created = await store.CreateAsync("demo", "Demo");
            var staging = Path.Combine(root, $".tmp-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            File.Copy(created.DatabasePath, Path.Combine(staging, ProjectDatabase.FileName));

            var listed = await store.ListAsync();

            var project = Assert.Single(listed);
            Assert.Equal("demo", project.Project.Id);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_corrupt_database_in_a_valid_project_still_fails_the_listing()
    {
        // A valid id is a project; damage there is reported, never skipped.
        var root = NewRoot();
        try
        {
            var broken = Path.Combine(root, "broken");
            Directory.CreateDirectory(broken);
            await File.WriteAllTextAsync(
                Path.Combine(broken, ProjectDatabase.FileName), "not a database");
            var store = NewStore(root);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.ListAsync());

            Assert.Contains("broken", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-project-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
