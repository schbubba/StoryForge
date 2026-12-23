namespace StoryForge.Tests;

/// <summary>
/// Test fixtures for packages from both the default distribution and the
/// archive. Archived story packages stay loadable for compatibility tests.
/// </summary>
internal static class TestWorkflowPackages
{
    private static readonly Lazy<string> AllLazy = new(CreateAll);

    public static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    public static string DefaultDirectory => Path.Combine(RepositoryRoot(), "workflows");

    public static string ArchiveDirectory => Path.Combine(RepositoryRoot(), "archive", "workflows");

    public static string AllDirectory => AllLazy.Value;

    private static string CreateAll()
    {
        var target = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-test-workflows-{Guid.NewGuid():N}");
        foreach (var source in new[] { DefaultDirectory, ArchiveDirectory })
        {
            foreach (var directory in Directory.GetDirectories(source))
            {
                CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
            }
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(target, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        };
        return target;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
