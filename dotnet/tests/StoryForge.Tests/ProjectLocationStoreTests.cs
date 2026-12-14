using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;

namespace StoryForge.Tests;

/// <summary>Location writes and reads share one SQLite transaction.</summary>
public sealed class ProjectLocationStoreTests
{
    [Fact]
    public async Task Update_does_not_return_a_row_deleted_by_a_concurrent_writer()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));
            var project = store.Create("Location project", null);
            var location = store.CreateLocation(
                project.ProjectId,
                "Radio room",
                "The tower.")!;

            using var deleteConnection = new SqliteConnection(
                $"Data Source={store.DatabasePath}");
            deleteConnection.Open();
            using var transaction = deleteConnection.BeginTransaction(deferred: false);
            using (var delete = deleteConnection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM project_locations
                    WHERE project_id = $project AND location_id = $id;
                    """;
                delete.Parameters.AddWithValue("$project", project.ProjectId);
                delete.Parameters.AddWithValue("$id", location.LocationId);
                Assert.Equal(1, delete.ExecuteNonQuery());
            }

            var update = Task.Run(() =>
                store.UpdateLocation(
                    project.ProjectId,
                    location.LocationId,
                    "Changed",
                    null));
            await Task.Delay(250);
            Assert.False(update.IsCompleted);

            transaction.Commit();
            var result = await update.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Null(result);
            Assert.Empty(store.ListLocations(project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Update_checks_the_location_before_the_name()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));
            var project = store.Create("Location project", null);

            Assert.Null(store.UpdateLocation(
                project.ProjectId,
                "location_missing",
                " ",
                null));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Create_checks_the_project_before_the_name()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));

            Assert.Null(store.CreateLocation("project_missing", " ", null));
        }
        finally
        {
            Delete(root);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-location-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
