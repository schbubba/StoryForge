using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Uploads;

/// <summary>Raised when an upload is refused. The status is the HTTP answer.</summary>
public sealed class UploadRejectedException : Exception
{
    public UploadRejectedException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}

/// <summary>
/// Stores one project file under a generated name. The supplied file name never
/// becomes a path: the stored name is the content hash plus the checked
/// extension, and the response carries the display name only.
/// </summary>
public sealed class UploadService
{
    /// <summary>The default largest file the route accepts.</summary>
    public const int DefaultMaxUploadBytes = 25 * 1024 * 1024;

    /// <summary>Room for the multipart boundaries around the file.</summary>
    public const long MultipartOverhead = 64 * 1024;

    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly Dictionary<string, string[]> AllowedTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".md"] = ["text/markdown", "text/plain"],
            [".txt"] = ["text/plain"],
            [".png"] = ["image/png"],
            [".jpg"] = ["image/jpeg"],
            [".jpeg"] = ["image/jpeg"],
            [".webp"] = ["image/webp"],
        };

    private readonly IProjectStore _projects;
    private readonly string _databasePath;
    private readonly ProjectUploadStore _uploads;
    private readonly object _storeGate = new();

    public UploadService(
        IProjectStore projects,
        string databasePath,
        ProjectUploadStore uploads,
        int maxUploadBytes = DefaultMaxUploadBytes)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(uploads);
        if (maxUploadBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxUploadBytes),
                "The upload limit must be positive.");
        }

        _projects = projects;
        _databasePath = Path.GetFullPath(databasePath);
        _uploads = uploads;
        MaxUploadBytes = maxUploadBytes;
    }

    /// <summary>The largest file this route accepts.</summary>
    public int MaxUploadBytes { get; }

    /// <summary>
    /// Stores one file and returns its id. Null means the project is unknown.
    /// </summary>
    /// <exception cref="UploadRejectedException">The file is empty, too large or refused.</exception>
    public UploadResultDto? Store(string projectId, IFormFile file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(file);

        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        if (file.Length == 0)
        {
            throw new UploadRejectedException(400, "The file is empty.");
        }

        if (file.Length > MaxUploadBytes)
        {
            throw TooLarge();
        }

        var displayName = Path.GetFileName(file.FileName);
        var extension = Path.GetExtension(displayName).ToLowerInvariant();
        if (!AllowedTypes.TryGetValue(extension, out var allowed))
        {
            throw new UploadRejectedException(
                415,
                $"The file type '{extension}' is not allowed.");
        }

        var declared = DeclaredType(file.ContentType);
        if (declared.Length > 0
            && !allowed.Contains(declared, StringComparer.OrdinalIgnoreCase)
            && !string.Equals(declared, "application/octet-stream", StringComparison.Ordinal))
        {
            throw new UploadRejectedException(
                415,
                $"The content type '{declared}' does not match '{extension}'.");
        }

        var bytes = Read(file);

        if (!ContentMatches(extension, bytes))
        {
            throw new UploadRejectedException(
                415,
                $"The file content does not match '{extension}'.");
        }

        var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var directory = Path.Combine(
            ProjectStorage.ProjectDirectory(_databasePath, projectId),
            "uploads");
        Directory.CreateDirectory(directory);
        HostPermissions.RestrictDirectory(directory);

        var mediaType = declared.Length > 0 ? declared : allowed[0];
        lock (_storeGate)
        {
            var path = Path.Combine(directory, artifactId + extension);
            if (!File.Exists(path))
            {
                // Write under a unique temporary name, then rename: a crash
                // never leaves a truncated file and parallel uploads do not
                // share one temporary file.
                var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllBytes(temporary, bytes);
                    File.Move(temporary, path, overwrite: true);
                }
                finally
                {
                    TryDelete(temporary);
                }

                HostPermissions.RestrictFile(path);
            }

            _uploads.Add(new ProjectUploadRecord(
                projectId,
                artifactId,
                displayName,
                mediaType,
                bytes.LongLength,
                $"projects/{projectId}/uploads/{artifactId}{extension}",
                DateTimeOffset.UtcNow));
        }

        return new UploadResultDto(
            artifactId,
            displayName,
            bytes.LongLength,
            mediaType);
    }

    /// <summary>
    /// The stored bytes of one upload, or null when the id is unknown. The id
    /// is the content hash, so the same file always has the same id.
    /// </summary>
    public UploadFile? Get(string projectId, string artifactId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (!IsArtifactId(artifactId) || _projects.Get(projectId) is null)
        {
            return null;
        }

        var upload = _uploads.Get(projectId, artifactId);
        if (upload is null)
        {
            return null;
        }

        var path = ProjectUploadStore.ResolvePath(_databasePath, upload);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        return new UploadFile(
            File.ReadAllBytes(path),
            upload.MediaType,
            upload.FileName);
    }

    private static bool IsArtifactId(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigitLower);

    private UploadRejectedException TooLarge() =>
        new(
            413,
            $"The file is larger than {MaxUploadBytes / (1024 * 1024)} MiB.");

    private static string DeclaredType(string? contentType) =>
        (contentType ?? string.Empty).Split(';')[0].Trim();

    private byte[] Read(IFormFile file)
    {
        using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream(
            (int)Math.Min(file.Length, MaxUploadBytes));
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// A text file must decode as UTF-8. An image must start with the magic
    /// bytes of its extension, so a renamed file is refused.
    /// </summary>
    private static bool ContentMatches(string extension, byte[] bytes) =>
        extension switch
        {
            ".png" => bytes.AsSpan().StartsWith(PngMagic),
            ".jpg" or ".jpeg" => bytes.Length >= 3
                && bytes[0] == 0xFF
                && bytes[1] == 0xD8
                && bytes[2] == 0xFF,
            ".webp" => bytes.Length >= 12
                && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => IsUtf8(bytes),
        };

    private static bool IsUtf8(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
