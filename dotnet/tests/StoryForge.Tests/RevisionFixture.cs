using System.Text;
using StoryForge.App.Web.Artifacts;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

internal static class RevisionFixture
{
    public static void Seed(
        WorkflowRunStore store,
        string projectId,
        string runId,
        string stepId,
        string content,
        string mediaType = "application/json")
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var extension = string.Equals(
                mediaType,
                "application/json",
                StringComparison.Ordinal)
            ? ".json"
            : ".txt";
        var directory = ProjectStorage.ArtifactsDirectory(store.DatabasePath, projectId);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, hash + extension), bytes);

        store.CreateRun(
            runId,
            Package(),
            "{}",
            null,
            null,
            projectId,
            new string('a', 64),
            "package");
        store.Transition(runId, WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        store.AddArtifact(new WorkflowArtifactRecord(
            runId,
            stepId,
            1,
            hash,
            mediaType,
            ProjectStorage.ArtifactRelativePath(projectId, hash + extension),
            bytes.LongLength,
            $"step:{stepId}#1",
            DateTimeOffset.UtcNow));
    }

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "artifact-test",
        "Artifact test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    public static void DeleteActiveRow(string database, string projectId, string artifactId)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM artifact_active_versions WHERE project_id = $project AND artifact_id = $artifact;";
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.ExecuteNonQuery();
    }

    public static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-revision-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    public static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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
