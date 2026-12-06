using StoryForge.App.Storage.Projects;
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
