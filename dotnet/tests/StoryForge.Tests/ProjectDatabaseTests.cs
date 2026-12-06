using Microsoft.Data.Sqlite;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectDatabaseTests
{
    [Fact]
    public async Task Creates_schema_v1_and_stores_the_project_row()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await using (var connection = await database.OpenAsync(create: true, readOnly: false))
            {
                await database.InsertProjectAsync(connection, project);

                Assert.Equal(ProjectDatabase.CurrentSchemaVersion, await UserVersionAsync(connection));
                Assert.Equal("wal", await ScalarAsync(connection, "PRAGMA journal_mode;"));
            }

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                var stored = await database.ReadProjectAsync(connection);
                Assert.Equal("demo", stored.Id);
                Assert.Equal("Demo", stored.Title);
                Assert.Equal(SampleData.Now, stored.CreatedAt);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_invalid_created_at_with_a_data_error()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("demo", "Demo", SampleData.Now));
            await ExecuteAsync(
                connection,
                "UPDATE projects SET created_at = 'not-a-date' WHERE id = 'demo';");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.ReadProjectAsync(connection));

            Assert.Contains("invalid created_at", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Applies_foreign_keys_and_a_busy_timeout()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);

            Assert.Equal("1", await ScalarAsync(connection, "PRAGMA foreign_keys;"));
            Assert.Equal("5000", await ScalarAsync(connection, "PRAGMA busy_timeout;"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_database_with_a_newer_schema()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);
            await using (var connection = await database.OpenAsync(create: true, readOnly: false))
            {
                await ExecuteAsync(connection, "PRAGMA user_version = 99;");
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            Assert.Contains("schema 99", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Upgrade StoryForge", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_uninitialized_database_on_open()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);
            await using (var connection = new SqliteConnection($"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            Assert.Contains("not an initialized", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_database_without_a_projects_table()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);
            await using (var connection = new SqliteConnection($"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, "CREATE TABLE other (id TEXT); PRAGMA user_version = 1;");
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            Assert.Contains("no projects table", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Read_only_open_does_not_create_a_missing_database()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: true));

            Assert.False(File.Exists(database.DatabasePath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_more_than_one_project_row()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("one", "One", SampleData.Now));
            await ExecuteAsync(
                connection,
                "INSERT INTO projects (id, title, created_at) "
                + "VALUES ('two', 'Two', '2026-12-06T09:30:00+00:00');");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.ReadProjectAsync(connection));

            Assert.Contains("more than one", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task<int> UserVersionAsync(SqliteConnection connection) =>
        Convert.ToInt32(await ScalarAsync(connection, "PRAGMA user_version;"), System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<string?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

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
