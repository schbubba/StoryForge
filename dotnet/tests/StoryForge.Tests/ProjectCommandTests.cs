using System.IO.Compression;
using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>The project backup and restore command line is parsed strictly.</summary>
public sealed class ProjectCommandTests
{
    [Fact]
    public void Parse_reads_backup_and_restore()
    {
        var backup = ProjectCommand.Parse(
            ["backup", "project_one", "--to", "out.zip", "--data", "state"]);
        Assert.Equal("backup", backup.Action);
        Assert.Equal("project_one", backup.ProjectId);
        Assert.Equal("out.zip", backup.ArchivePath);
        Assert.Equal("state", backup.DataDirectory);
        Assert.False(backup.Force);

        var restore = ProjectCommand.Parse(
            ["restore", "out.zip", "--force"]);
        Assert.Equal("restore", restore.Action);
        Assert.Equal("out.zip", restore.ArchivePath);
        Assert.True(restore.Force);
        Assert.Equal("data", restore.DataDirectory);
    }

    [Fact]
    public async Task Application_backs_up_and_restores_one_project()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-command-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source");
            var database = Path.Combine(source, "runs.db");
            _ = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Command", null);
            var archive = Path.Combine(root, "command.zip");
            var output = new StringWriter();
            var error = new StringWriter();

            var backup = await Application.RunAsync(
                ["project", "backup", project.ProjectId, "--to", archive, "--data", source],
                output,
                error);
            Assert.Equal(0, backup);
            Assert.True(File.Exists(archive));
            Assert.Contains(project.ProjectId, output.ToString());

            var target = Path.Combine(root, "target");
            var restore = await Application.RunAsync(
                ["project", "restore", archive, "--data", target],
                output,
                error);
            Assert.Equal(0, restore);
            var restored = new ProjectStore(Path.Combine(target, "runs.db"));
            Assert.NotNull(restored.Get(project.ProjectId));

            var usage = await Application.RunAsync(
                ["project", "restore"],
                output,
                error);
            Assert.Equal(2, usage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Application_returns_3_for_a_malformed_format_marker()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-command-bad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "format.json"), "not json");
            var archive = Path.Combine(root, "bad.zip");
            ZipFile.CreateFromDirectory(staging, archive);
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                ["project", "restore", archive, "--data", Path.Combine(root, "data")],
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("not valid JSON", error.ToString());
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Application_returns_3_when_the_data_directory_is_a_file()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-command-data-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "not-a-directory");
            await File.WriteAllTextAsync(file, "x");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                ["project", "restore", "missing.zip", "--data", file],
                output,
                error);

            Assert.Equal(3, code);
            Assert.StartsWith("Cannot run 'project':", error.ToString());
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Parse_refuses_an_unknown_action_and_missing_values()
    {
        Assert.Throws<ArgumentException>(() => ProjectCommand.Parse(["delete"]));
        Assert.Throws<ArgumentException>(() => ProjectCommand.Parse(["backup"]));
        Assert.Throws<ArgumentException>(
            () => ProjectCommand.Parse(["backup", "project_one"]));
        Assert.Throws<ArgumentException>(
            () => ProjectCommand.Parse(["restore", "out.zip", "--to", "x"]));
        Assert.Throws<ArgumentException>(
            () => ProjectCommand.Parse(["restore", "out.zip", "--data"]));
    }
}
