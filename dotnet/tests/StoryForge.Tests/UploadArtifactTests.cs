using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Uploads;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>An upload as a project artifact: listing, paging and backup.</summary>
public sealed class UploadArtifactTests
{
    [Fact]
    public void An_upload_survives_a_project_backup_and_restore()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.Create("Uploads", null);
            var uploads = new ProjectUploadStore(store.DatabasePath);
            var (artifactId, bytes) = AddUpload(data, project.ProjectId, uploads, "brief.md");

            var archive = Path.Combine(root, "backup.zip");
            ProjectBackup.Create(store.DatabasePath, project.ProjectId, archive);

            var restoredRoot = Path.Combine(root, "restored");
            var restoredStore = new WorkflowRunStore(Path.Combine(restoredRoot, "runs.db"));
            var restoredProjects = new ProjectStore(restoredStore.DatabasePath);
            ProjectBackup.Restore(restoredStore.DatabasePath, archive);

            var restoredUploads = new ProjectUploadStore(restoredStore.DatabasePath);
            var restored = Assert.Single(restoredUploads.List(project.ProjectId));
            Assert.Equal("brief.md", restored.FileName);

            var api = new ArtifactApi(restoredStore, restoredProjects, restoredUploads);
            var family = Assert.Single(api.List(project.ProjectId)!.Families);
            Assert.Equal(ArtifactApi.UploadType, family.ArtifactType);
            Assert.Equal("brief.md", family.Versions[0].FileName);
            Assert.Equal(bytes, api.Content(project.ProjectId, artifactId, 1)!.Bytes);

            // A restored project still takes a new upload: the primary key came
            // back with the table, so the upsert works.
            var (secondId, secondBytes) = AddUpload(
                restoredRoot,
                project.ProjectId,
                restoredUploads,
                "outline.md",
                "# Outline\n");
            Assert.Equal(2, restoredUploads.List(project.ProjectId).Count);
            Assert.Contains(
                api.List(project.ProjectId)!.Families,
                family => family.ArtifactId == secondId);
            Assert.Equal(secondBytes, api.Content(project.ProjectId, secondId, 1)!.Bytes);

            var manifest = File.ReadAllText(Path.Combine(
                restoredRoot,
                "projects",
                project.ProjectId,
                "artifacts",
                "manifest.json"));
            Assert.Contains("brief.md", manifest, StringComparison.Ordinal);
            Assert.Contains("outline.md", manifest, StringComparison.Ordinal);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void An_upload_does_not_move_the_artifact_page_offset()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.Create("Paging", null);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            RevisionFixture.Seed(store, project.ProjectId, "run_b", "notes", "{\"title\":\"B\"}");
            RevisionFixture.Seed(store, project.ProjectId, "run_c", "draft", "{\"title\":\"C\"}");
            var uploads = new ProjectUploadStore(store.DatabasePath);
            AddUpload(data, project.ProjectId, uploads, "brief.md");

            var api = new ArtifactApi(store, projects, uploads);

            var first = api.List(project.ProjectId, limit: 2, offset: 0)!;
            Assert.Contains(first.Families, family => family.ArtifactType == ArtifactApi.UploadType);
            Assert.Equal(
                2,
                first.Families
                    .Where(family => family.ArtifactType != ArtifactApi.UploadType)
                    .Sum(family => family.Versions.Count));
            Assert.True(first.HasMore);
            Assert.Equal(4, first.Total);

            // The next page starts where the artifact versions ended, not after
            // the upload that rode on the first page.
            var second = api.List(project.ProjectId, limit: 2, offset: 2)!;
            Assert.DoesNotContain(
                second.Families,
                family => family.ArtifactType == ArtifactApi.UploadType);
            Assert.Equal(1, second.Families.Sum(family => family.Versions.Count));
            Assert.False(second.HasMore);
        }
        finally
        {
            Delete(root);
        }
    }

    private static (string ArtifactId, byte[] Bytes) AddUpload(
        string data,
        string projectId,
        ProjectUploadStore uploads,
        string fileName,
        string content = "# Brief\n")
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var directory = Path.Combine(data, "projects", projectId, "uploads");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, artifactId + ".md"), bytes);
        uploads.Add(new ProjectUploadRecord(
            projectId,
            artifactId,
            fileName,
            "text/markdown",
            bytes.LongLength,
            $"projects/{projectId}/uploads/{artifactId}.md",
            DateTimeOffset.UtcNow));
        return (artifactId, bytes);
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-upload-artifact-{Guid.NewGuid():N}");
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
