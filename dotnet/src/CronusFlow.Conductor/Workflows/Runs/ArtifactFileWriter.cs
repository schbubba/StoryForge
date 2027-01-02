using CronusFlow.Conductor.Projects;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>
/// Writes content-addressed artifact files atomically, choosing the project
/// directory when the producing run belongs to a project.
/// </summary>
internal static class ArtifactFileWriter
{
    public static string RelativePathFor(
        string? projectId,
        string artifactId,
        string extension)
    {
        var fileName = artifactId + extension;
        return projectId is null
            ? Path.Combine("artifacts", fileName).Replace('\\', '/')
            : ProjectStorage.ArtifactRelativePath(projectId, fileName);
    }

    public static string Write(
        string databasePath,
        string? projectId,
        string artifactId,
        string extension,
        byte[] bytes)
    {
        var relativePath = RelativePathFor(projectId, artifactId, extension);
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

    /// <summary>Writes one organization document file atomically under the organization area.</summary>
    public static string WriteOrganizationDocument(
        string databasePath,
        string organizationId,
        string fileName,
        byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var relativePath = OrganizationStorage.DocumentRelativePath(organizationId, fileName);
        var dataDirectory = OrganizationStorage.OrganizationDirectory(databasePath, organizationId);
        var path = Path.Combine(
            dataDirectory,
            "documents",
            fileName);
        if (!ProjectStorage.IsUnderData(ProjectStorage.DataDirectory(databasePath), path))
        {
            throw new InvalidOperationException("The organization document path leaves the data directory.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || new FileInfo(path).Length != bytes.LongLength)
        {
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
        "application/pdf" => ".pdf",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
        "text/markdown" => ".md",
        "text/csv" => ".csv",
        _ => ".bin",
    };
}
