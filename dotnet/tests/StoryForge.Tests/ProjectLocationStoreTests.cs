using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Projects;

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
    public async Task A_location_change_ahead_of_a_conditional_update_makes_the_etag_stale()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));
            var project = store.Create("Location project", null);
            var etag = ProjectEtags.For(project);

            using var locationConnection = new SqliteConnection(
                $"Data Source={store.DatabasePath}");
            locationConnection.Open();
            using var transaction = locationConnection.BeginTransaction(deferred: false);
            using (var insert = locationConnection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO project_locations (
                        project_id, location_id, name, description, created_at, updated_at)
                    VALUES ($project, $id, $name, NULL, $now, $now);
                    """;
                var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                insert.Parameters.AddWithValue("$project", project.ProjectId);
                insert.Parameters.AddWithValue("$id", "location_racing");
                insert.Parameters.AddWithValue("$name", "Radio room");
                insert.Parameters.AddWithValue("$now", now);
                Assert.Equal(1, insert.ExecuteNonQuery());
            }

            using (var touch = locationConnection.CreateCommand())
            {
                touch.Transaction = transaction;
                touch.CommandText =
                    "UPDATE projects SET updated_at = $now WHERE project_id = $id;";
                touch.Parameters.AddWithValue(
                    "$now",
                    DateTimeOffset.UtcNow.AddMinutes(1).ToString("O", CultureInfo.InvariantCulture));
                touch.Parameters.AddWithValue("$id", project.ProjectId);
                Assert.Equal(1, touch.ExecuteNonQuery());
            }

            var update = Task.Run(() => store.UpdateIfMatch(
                project.ProjectId,
                "Changed",
                null,
                null,
                etag));
            await Task.Delay(250);
            Assert.False(update.IsCompleted);

            transaction.Commit();
            var result = await update.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(ProjectConditionalOutcome.PreconditionFailed, result.Outcome);
            Assert.Equal("Location project", store.Get(project.ProjectId)!.Name);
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
