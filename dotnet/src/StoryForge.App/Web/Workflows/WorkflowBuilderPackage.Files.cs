using System.IO.Compression;
using System.Text;

namespace StoryForge.App.Web.Workflows;

internal static partial class WorkflowBuilderPackage
{
    /// <summary>Writes a package directory into a zip archive and returns it as base64.</summary>
    public static string ZipDirectoryBase64(string directory)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var files = Directory
                .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(directory, file)
                    .Replace('\\', '/');
                var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                using var output = entry.Open();
                using var input = File.OpenRead(file);
                input.CopyTo(output);
            }
        }

        return Convert.ToBase64String(memory.ToArray());
    }

    /// <summary>
    /// Extracts an archive into a fresh directory using only safe allowed files,
    /// then returns the directory that holds workflow.yaml.
    /// </summary>
    public static string ExtractPackage(string base64, string destination)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("The package archive is not valid base64.", nameof(base64), exception);
        }

        Directory.CreateDirectory(destination);
        using var memory = new MemoryStream(bytes);
        using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxArchiveEntries)
        {
            throw new ArgumentException(
                $"A package archive can contain at most {MaxArchiveEntries} entries.");
        }

        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            var relative = NormalizePackagePath(entry.FullName);
            if (relative is null)
            {
                throw new ArgumentException(
                    $"Archive entry '{entry.FullName}' is not a safe package path.");
            }

            if (!HasAllowedExtension(relative))
            {
                throw new ArgumentException(
                    $"Package file '{relative}' is not a YAML, Markdown, JSON or text file.");
            }

            if (entry.Length > MaxArchiveFileBytes)
            {
                throw new ArgumentException(
                    $"Package file '{relative}' is larger than the import limit.");
            }

            if (entry.Length > MaxArchiveTotalBytes - total)
            {
                throw new ArgumentException(
                    "The package archive is larger than the import limit.");
            }

            var target = ContainedPath(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = File.Create(target);
            var copied = CopyLimited(input, output, MaxArchiveFileBytes);
            total += copied;
            if (total > MaxArchiveTotalBytes)
            {
                throw new ArgumentException(
                    "The package archive is larger than the import limit.");
            }
        }

        var rootManifest = Path.Combine(destination, ManifestFileName);
        if (File.Exists(rootManifest))
        {
            return destination;
        }

        var topLevel = Directory.GetDirectories(destination);
        if (topLevel.Length == 1)
        {
            var nestedManifest = Path.Combine(topLevel[0], ManifestFileName);
            if (File.Exists(nestedManifest))
            {
                return topLevel[0];
            }
        }

        throw new ArgumentException(
            "The package archive does not contain workflow.yaml at its root.");
    }

    /// <summary>Copies a package directory to a new target without following links.</summary>
    public static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(
            source,
            "*",
            SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (var file in Directory.EnumerateFiles(
            source,
            "*",
            SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Deletes a staging or package directory, ignoring cleanup failures.</summary>
    public static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Reads the non-manifest, non-model files of an imported package.</summary>
    public static Dictionary<string, string> ReadAdditionalFiles(
        string root,
        IReadOnlyCollection<string> modelPaths)
    {
        var reserved = new HashSet<string>(
            modelPaths.Select(path => path.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase)
        {
            ManifestFileName,
        };
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (reserved.Contains(relative))
            {
                continue;
            }

            if (!HasAllowedExtension(relative)
                || new FileInfo(file).Length > MaxArchiveFileBytes)
            {
                continue;
            }

            files[relative] = File.ReadAllText(file, Encoding.UTF8);
        }

        return files;
    }

    internal static string? NormalizePackagePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 0
            || normalized.StartsWith('/')
            || Path.IsPathRooted(value)
            || normalized.Contains(':'))
        {
            return null;
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0
            || parts.Any(part => part is "." or ".." or ""))
        {
            return null;
        }

        return string.Join('/', parts);
    }

    private static void WriteText(string root, string relative, string content)
    {
        var target = ContainedPath(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content, new UTF8Encoding(false));
    }

    private static string ContainedPath(string root, string relative)
    {
        var fullRoot = Path.GetFullPath(root);
        var target = Path.GetFullPath(Path.Combine(
            fullRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        var contained = Path.GetRelativePath(fullRoot, target);
        if (contained == ".."
            || contained.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(contained))
        {
            throw new ArgumentException($"Path '{relative}' must stay inside the package.");
        }

        return target;
    }

    private static long CopyLimited(Stream input, Stream output, long limit)
    {
        var buffer = new byte[8192];
        long written = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > limit)
            {
                throw new ArgumentException(
                    "A package file is larger than the import limit.");
            }

            output.Write(buffer, 0, read);
        }

        return written;
    }
}
