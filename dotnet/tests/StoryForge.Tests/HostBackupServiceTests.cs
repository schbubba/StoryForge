using StoryForge.App.Web.Settings;

namespace StoryForge.Tests;

/// <summary>Host backup staging stays private while the archive is written.</summary>
public sealed class HostBackupServiceTests
{
    [Fact]
    public async Task Backup_staging_tree_is_owner_only_while_running()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var data = TemporaryDirectory();
        var projectFile = Path.Combine(data, "projects", "p1", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(projectFile)!);
        File.WriteAllText(projectFile, "private");
        File.WriteAllText(Path.Combine(data, "host-settings.json"), "{}");
        try
        {
            var service = new HostBackupService(data);
            string? observed = null;

            await service.CreateAsync(staging =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                observed = staging;
                Assert.StartsWith(data, staging, StringComparison.Ordinal);
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    new DirectoryInfo(staging).UnixFileMode);
                foreach (var directory in Directory.EnumerateDirectories(
                             staging,
                             "*",
                             SearchOption.AllDirectories))
                {
                    Assert.Equal(
                        UnixFileMode.UserRead
                        | UnixFileMode.UserWrite
                        | UnixFileMode.UserExecute,
                        new DirectoryInfo(directory).UnixFileMode);
                }

                foreach (var file in Directory.EnumerateFiles(
                             staging,
                             "*",
                             SearchOption.AllDirectories))
                {
                    Assert.Equal(
                        UnixFileMode.UserRead | UnixFileMode.UserWrite,
                        File.GetUnixFileMode(file));
                }

                Assert.True(File.Exists(
                    Path.Combine(staging, "projects", "p1", "notes.txt")));
            });

            Assert.NotNull(observed);
            Assert.False(Directory.Exists(observed));
        }
        finally
        {
            Delete(data);
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-backup-service-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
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
