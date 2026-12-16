using StoryForge.Conductor.Projects;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// Writes content-addressed artifact files atomically, choosing the project
/// directory when the producing run belongs to a project.
/// </summary>
internal static class ArtifactFileWriter
{
    public static string Write(
        string databasePath,
        string? projectId,
        string artifactId,
        string extension,
        byte[] bytes)
    {
        var fileName = artifactId + extension;
        var relativePath = projectId is null
            ? Path.Combine("artifacts", fileName).Replace('\\', '/')
            : ProjectStorage.ArtifactRelativePath(projectId, fileName);
        var dataDirectory = ProjectStorage.DataDirectory(databasePath);
        var path = Path.Combine(
            dataDirectory,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || new FileInfo(path).Length != bytes.LongLength)
        {
            // Stage under a unique temporary name, then rename: a stopped write
            // never leaves a truncated file under the final content address.
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        return relativePath;
    }

    public static string ExtensionFor(string mediaType) => mediaType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/webp" => ".webp",
        "image/svg+xml" => ".svg",
        "audio/wav" or "audio/x-wav" => ".wav",
        "audio/mpeg" => ".mp3",
        "audio/flac" => ".flac",
        "audio/ogg" => ".ogg",
        "video/mp4" => ".mp4",
        "video/webm" => ".webm",
        "application/zip" => ".zip",
        _ => ".bin",
    };
}
