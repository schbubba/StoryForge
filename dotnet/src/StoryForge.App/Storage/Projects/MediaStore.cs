using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StoryForge.ShortDrama.Tools;

namespace StoryForge.App.Storage.Projects;

/// <summary>A media file written under a project's <c>media/</c> directory.</summary>
public sealed record StoredMediaArtifact(
    string MediaId,
    string Path,
    string ContentHash,
    StoryToolArtifact Artifact);

/// <summary>
/// Append-only media storage. A tool result's media files are immutable once
/// written and are named by a generated id, never by caller-supplied paths.
/// </summary>
public sealed class MediaStore
{
    /// <summary>Directory under a project that holds generated media.</summary>
    public const string DirectoryName = "media";

    private static readonly HashSet<string> AllowedExtensions = new(
        new[] { ".svg", ".png", ".jpg", ".jpeg", ".webp", ".wav", ".mp3", ".mp4" },
        StringComparer.OrdinalIgnoreCase);

    private readonly TimeProvider _clock;

    public MediaStore(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    public async Task<StoredMediaArtifact> WriteAsync(
        string projectDirectory,
        StoryToolArtifact artifact,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(artifact);
        artifact.Validate();

        var extension = System.IO.Path.GetExtension(artifact.FileName);
        if (string.IsNullOrEmpty(extension) || !AllowedExtensions.Contains(extension))
        {
            throw new InvalidDataException(
                $"Media filename '{artifact.FileName}' has an unsupported extension.");
        }

        var directory = System.IO.Path.Combine(projectDirectory, DirectoryName);
        System.IO.Directory.CreateDirectory(directory);
        var timestamp = _clock.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var mediaId = $"media-{timestamp}-{Guid.NewGuid():N}";
        var path = System.IO.Path.Combine(directory, $"{mediaId}{extension}");
        var bytes = Convert.FromBase64String(artifact.ContentBase64);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);

        return new StoredMediaArtifact(
            mediaId,
            path,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            artifact);
    }

    /// <summary>Tries the supported extensions when reading a media node.</summary>
    public static IEnumerable<string> CandidatePaths(string projectDirectory, string mediaId)
    {
        foreach (var extension in AllowedExtensions.OrderBy(value => value, StringComparer.Ordinal))
        {
            yield return System.IO.Path.Combine(
                projectDirectory, DirectoryName, $"{mediaId}{extension}");
        }
    }

    public static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
