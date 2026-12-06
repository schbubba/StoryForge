using Microsoft.Data.Sqlite;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Projects;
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
