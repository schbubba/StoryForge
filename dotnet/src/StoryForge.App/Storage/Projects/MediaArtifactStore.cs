using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>Values written to a stored media result's status field.</summary>
public static class MediaResultStatus
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

/// <summary>The durable metadata of one stored media file.</summary>
public sealed record MediaAssetRecord
{
    public required string MediaId { get; init; }

    public required string ArtifactType { get; init; }

    public required string FileName { get; init; }

    public required string MediaType { get; init; }

    public required string ContentHash { get; init; }

    public required long ByteLength { get; init; }

    public double? DurationSeconds { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(MediaId);
        if (!ArtifactTypes.IsMedia(ArtifactType))
        {
            throw new InvalidDataException(
                $"'{ArtifactType}' is not a generated media artifact type.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(FileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(MediaType);
        if (ContentHash is not { Length: 64 }
            || !ContentHash.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new InvalidDataException(
                "A media content hash must be a lowercase SHA-256 hex digest.");
        }

        if (ByteLength < 1)
        {
            throw new InvalidDataException("A stored media file is empty.");
        }

        if (DurationSeconds is <= 0)
        {
            throw new InvalidDataException("A media duration must be positive when present.");
        }

        if (Width is <= 0 || Height is <= 0)
        {
            throw new InvalidDataException("Media dimensions must be positive when present.");
        }
    }
}

public sealed record MediaInputRecord(
    string ArtifactId,
    int Version,
    string ArtifactType,
    string ContentHash);

public sealed record MediaProvenanceRecord
{
    public required string EngineId { get; init; }

    public required string EngineVersion { get; init; }

    public required string ModelId { get; init; }

    public required string Licence { get; init; }

    public string? Attribution { get; init; }

    public required string Execution { get; init; }

    public required int Seed { get; init; }

    public required IReadOnlyDictionary<string, string> Parameters { get; init; }

    public required IReadOnlyList<MediaInputRecord> Inputs { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }
}

public sealed record MediaFailureRecord(string Code, string Message);

/// <summary>
/// The durable record of one media generation: metadata and provenance, never
/// the bytes themselves (those live beside it under <c>media/&lt;id&gt;/</c>).
/// </summary>
public sealed record MediaResultRecord
{
    public required string Status { get; init; }

    public required string Modality { get; init; }

    public required string RequestId { get; init; }

    public required IReadOnlyList<MediaAssetRecord> Assets { get; init; }

    public required MediaProvenanceRecord Provenance { get; init; }

    public MediaFailureRecord? Error { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string ContractVersion { get; init; }

    public void Validate()
    {
        if (Status is not (MediaResultStatus.Succeeded or MediaResultStatus.Failed))
        {
            throw new InvalidDataException($"Unknown media result status '{Status}'.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Modality);
        ArgumentException.ThrowIfNullOrWhiteSpace(RequestId);
        ArgumentNullException.ThrowIfNull(Assets);
        ArgumentNullException.ThrowIfNull(Provenance);

        foreach (var asset in Assets)
        {
            asset.Validate();
        }

        if (Status == MediaResultStatus.Succeeded && (Assets.Count == 0 || Error is not null))
        {
            throw new InvalidDataException(
                "A succeeded media result needs assets and no error.");
        }

        if (Status == MediaResultStatus.Failed && (Assets.Count > 0 || Error is null))
        {
            throw new InvalidDataException(
                "A failed media result needs an error and no assets.");
        }

        if (Provenance.CompletedAt < Provenance.StartedAt)
        {
            throw new InvalidDataException("A media result completes before it starts.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Provenance.EngineId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Provenance.ModelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Provenance.Licence);
    }
}

public sealed record MediaManifest(MediaAssetRecord Asset, DateTimeOffset CreatedAt);

public sealed record StoredMediaAsset(
    MediaAssetRecord Asset,
    string Directory,
    string Path);

public sealed record StoredMediaResult(
    string ResultId,
    string Path,
    string ContentHash,
    MediaResultRecord Result);

/// <summary>
/// Append-only media storage. Each generated file lives in its own
/// <c>media/&lt;media-id&gt;/</c> directory as <c>asset.&lt;ext&gt;</c> with a
/// <c>manifest.json</c>; invocation records live under <c>media/results/</c>.
/// A written file is never rewritten.
/// </summary>
public sealed class MediaArtifactStore
{
    /// <summary>Directory under a project that holds generated media.</summary>
    public const string DirectoryName = "media";

    public const string ResultsDirectoryName = "results";
    public const string AssetBaseName = "asset";
    public const string ManifestFileName = "manifest.json";

    private static readonly IReadOnlyDictionary<string, string> Extensions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/svg+xml"] = ".svg",
            ["image/png"] = ".png",
            ["image/jpeg"] = ".jpg",
            ["image/webp"] = ".webp",
            ["audio/wav"] = ".wav",
            ["audio/mpeg"] = ".mp3",
            ["audio/flac"] = ".flac",
            ["audio/ogg"] = ".ogg",
            ["video/mp4"] = ".mp4",
            ["video/webm"] = ".webm",
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly TimeProvider _clock;

    public MediaArtifactStore(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>Maps a supported media type to the extension it is stored under.</summary>
    /// <exception cref="InvalidDataException">The media type is not supported.</exception>
    public static string ExtensionFor(string mediaType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        return Extensions.TryGetValue(mediaType.Trim(), out var extension)
            ? extension
            : throw new InvalidDataException(
                $"Media type '{mediaType}' is not supported. Supported media types: "
                + string.Join(", ", Extensions.Keys.OrderBy(key => key, StringComparer.Ordinal))
                + ".");
    }

    public static bool IsSupported(string mediaType) =>
        !string.IsNullOrWhiteSpace(mediaType) && Extensions.ContainsKey(mediaType.Trim());

    public static string PathFor(string projectDirectory, string mediaId, string fileName) =>
        Path.Combine(
            projectDirectory,
            DirectoryName,
            RequireSegment(mediaId, nameof(mediaId)),
            RequireFileName(fileName));

    /// <summary>
    /// The project-relative path a result record stores: <c>media/&lt;id&gt;/&lt;file&gt;</c>.
    /// A moved or copied project resolves it against its new root.
    /// </summary>
    public static string RelativePathFor(string mediaId, string fileName) =>
        $"{DirectoryName}/{RequireSegment(mediaId, nameof(mediaId))}/"
        + RequireFileName(fileName);

    /// <summary>Resolves a stored media path, relative to the project or absolute.</summary>
    public static string ResolvePath(string projectDirectory, string storedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(storedPath);
        return Path.IsPathRooted(storedPath)
            ? storedPath
            : Path.Combine(
                projectDirectory, storedPath.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>
    /// The project-relative path a timeline clip carries for a stored media path.
    /// Relative records stay as they are; a legacy absolute record is still made
    /// relative to the current project root.
    /// </summary>
    public static string StoredRelativePath(string projectDirectory, string storedPath) =>
        Path.GetRelativePath(projectDirectory, ResolvePath(projectDirectory, storedPath))
            .Replace('\\', '/');

    /// <summary>Removes one asset directory after a failed attempt; best effort.</summary>
    public static void DeleteAsset(string projectDirectory, string mediaId)
    {
        try
        {
            var directory = Path.Combine(
                projectDirectory, DirectoryName, RequireSegment(mediaId, nameof(mediaId)));
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Cleanup must never replace the error that caused the failure.
        }
    }

    public static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public async Task<StoredMediaAsset> WriteAssetAsync(
        string projectDirectory,
        GeneratedMediaAsset artifact,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(artifact);
        if (artifact.Content.Length == 0)
        {
            throw new InvalidDataException("A generated media asset must contain at least one byte.");
        }

        if (!ArtifactTypes.IsMedia(artifact.ArtifactType))
        {
            throw new InvalidDataException(
                $"'{artifact.ArtifactType}' is not a generated media artifact type.");
        }

        var extension = ExtensionFor(artifact.MediaType);
        var mediaId = NewId("media");
        var directory = Path.Combine(projectDirectory, DirectoryName, mediaId);
        Directory.CreateDirectory(directory);

        var fileName = AssetBaseName + extension;
        var path = Path.Combine(directory, fileName);
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllBytesAsync(temporary, artifact.Content, cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, path, overwrite: false);

        var asset = new MediaAssetRecord
        {
            MediaId = mediaId,
            ArtifactType = artifact.ArtifactType,
            FileName = fileName,
            MediaType = artifact.MediaType.Trim(),
            ContentHash = Sha256(artifact.Content),
            ByteLength = artifact.Content.LongLength,
            DurationSeconds = artifact.DurationSeconds,
            Width = artifact.Width,
            Height = artifact.Height,
        };
        asset.Validate();

        await WriteManifestAsync(
                directory,
                new MediaManifest(asset, _clock.GetUtcNow()),
                cancellationToken)
            .ConfigureAwait(false);

        return new StoredMediaAsset(asset, directory, path);
    }

    public async Task<StoredMediaResult> WriteResultAsync(
        string projectDirectory,
        MediaResultRecord result,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(result);
        result.Validate();

        var directory = Path.Combine(projectDirectory, DirectoryName, ResultsDirectoryName);
        Directory.CreateDirectory(directory);

        var timestamp = _clock.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var resultId = $"media-result-{timestamp}-{Guid.NewGuid():N}";
        var path = Path.Combine(directory, $"{resultId}.json");
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        var json = JsonSerializer.Serialize(result, JsonOptions);
        await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: false);

        return new StoredMediaResult(
            resultId,
            path,
            Sha256(Encoding.UTF8.GetBytes(json)),
            result);
    }

    /// <summary>Reads one asset manifest; a missing manifest is not an error.</summary>
    /// <exception cref="InvalidDataException">
    /// The manifest is malformed, points at another asset or declares an
    /// unsupported media type.
    /// </exception>
    public async Task<MediaManifest?> ReadManifestAsync(
        string projectDirectory,
        string mediaId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var id = RequireSegment(mediaId, nameof(mediaId));
        var path = Path.Combine(projectDirectory, DirectoryName, id, ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        MediaManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<MediaManifest>(
                await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false),
                JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Media manifest '{path}' is not valid JSON.", exception);
        }

        if (manifest?.Asset is null)
        {
            throw new InvalidDataException($"Media manifest '{path}' has no asset.");
        }

        manifest.Asset.Validate();
        if (!string.Equals(manifest.Asset.MediaId, id, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Media manifest '{path}' describes '{manifest.Asset.MediaId}', not '{id}'.");
        }

        _ = ExtensionFor(manifest.Asset.MediaType);
        _ = RequireFileName(manifest.Asset.FileName);
        return manifest;
    }

    private async Task WriteManifestAsync(
        string directory,
        MediaManifest manifest,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, ManifestFileName);
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: false);
    }

    private string NewId(string prefix)
    {
        var timestamp = _clock.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        return $"{prefix}-{timestamp}-{Guid.NewGuid():N}";
    }

    private static string RequireSegment(string value, string parameter)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 128
            || trimmed is "." or ".."
            || trimmed.IndexOfAny(['/', '\\']) >= 0
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"'{value}' is not a media directory name.", parameter);
        }

        return trimmed;
    }

    private static string RequireFileName(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 255
            || trimmed is "." or ".."
            || trimmed.IndexOfAny(['/', '\\']) >= 0
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidDataException($"'{value}' is not a stored media file name.");
        }

        return trimmed;
    }
}
