namespace StoryForge.App.Security;

/// <summary>
/// POSIX modes for host state that holds credentials: owner-only access. The
/// calls are no-ops on Windows, where the user profile already carries the ACL.
/// </summary>
internal static class HostPermissions
{
    public static void RestrictDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            new DirectoryInfo(path).UnixFileMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        }
    }

    public static void RestrictFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
