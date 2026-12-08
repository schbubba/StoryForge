namespace StoryForge.App.Storage;

public sealed partial class DraftStore
{
    /// <summary>
    /// Resolves a draft artifact id as one directory name under the drafts root.
    /// Ids are ids, not paths: a rooted path, a separator or a traversal segment
    /// is refused, and a directory reached through a link is refused as well.
    /// </summary>
    /// <exception cref="InvalidDataException">The id is not a contained directory name.</exception>
    internal static string ResolveDraftId(string root, string id, string kind)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException($"{kind} id is required.", nameof(id));
        }

        if (Path.IsPathRooted(id)
            || id.IndexOfAny(['/', '\\']) >= 0
            || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || id is "." or "..")
        {
            throw new InvalidDataException(
                $"{kind} id '{id}' must be a single directory name under '{root}'.");
        }

        var fullRoot = Path.GetFullPath(root);
        var candidate = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.Combine(fullRoot, id)));
        if (!string.Equals(
            Path.GetRelativePath(fullRoot, candidate),
            id,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{kind} id '{id}' must be a single directory name under '{root}'.");
        }

        EnsureNotLink(candidate, kind, id);
        return candidate;
    }

    /// <summary>
    /// Accepts a directory already produced by the store and checks it is still
    /// inside the drafts root and not a link. Internal callers hold directories;
    /// ids from commands go through <see cref="ResolveDraftId"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The directory is outside the root or is a link.</exception>
    internal static string ResolveDraftDirectory(string root, string directory, string kind)
    {
        var fullRoot = Path.GetFullPath(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var relative = Path.GetRelativePath(fullRoot, full);
        if (Path.IsPathRooted(relative)
            || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{kind} directory '{directory}' is outside '{root}'.");
        }

        var current = fullRoot;
        foreach (var segment in relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            EnsureNotLink(current, kind, directory);
        }

        return full;
    }

    private static void EnsureNotLink(string path, string kind, string name)
    {
        if (System.IO.Directory.Exists(path)
            && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                $"{kind} '{name}' resolves through a link; refusing to use it.");
        }
    }
}
