using System.Text.Json;

namespace StoryForge.App.Storage.Projects;

/// <summary>One immutable rendered audio asset, shared by every line that reuses it.</summary>
public sealed record VoiceAssetRecord
{
    public required string CacheKey { get; init; }
    public required string Engine { get; init; }
    public required string VoiceId { get; init; }
    public required double Rate { get; init; }
    public required double Pitch { get; init; }
    public required double LoudnessDbfs { get; init; }
    public required string MediaId { get; init; }
    public required string Path { get; init; }
    public required string ContentHash { get; init; }
    public required long ByteLength { get; init; }
    public double? DurationSeconds { get; init; }
}

/// <summary>One rendered or cached dialogue line.</summary>
public sealed record VoiceLineRecord
{
    /// <summary>The episode the line belongs to; empty for project-level renders.</summary>
    public string EpisodeId { get; init; } = string.Empty;

    public required string LineId { get; init; }
    public required string SceneId { get; init; }
    public required string CharacterId { get; init; }
    public required string Text { get; init; }
    public required string Engine { get; init; }
    public required string VoiceId { get; init; }
    public required double Rate { get; init; }
    public required double Pitch { get; init; }
    public required double LoudnessDbfs { get; init; }
    public required string CacheKey { get; init; }
    public required string MediaId { get; init; }
    public required string Path { get; init; }
    public required string ContentHash { get; init; }
    public required long ByteLength { get; init; }
    public double? DurationSeconds { get; init; }
}

/// <summary>The cache index and every rendered line, loaded from one manifest.</summary>
public sealed record VoiceManifest
{
    /// <summary>The rendered audio assets, keyed by cache key.</summary>
    public IReadOnlyList<VoiceAssetRecord> Assets { get; init; } = Array.Empty<VoiceAssetRecord>();

    /// <summary>One entry per dialogue line, including repeated text.</summary>
    public IReadOnlyList<VoiceLineRecord> Lines { get; init; } = Array.Empty<VoiceLineRecord>();

    /// <summary>An empty manifest.</summary>
    public static VoiceManifest Empty { get; } = new();
}

/// <summary>
/// Stores <c>voice/manifest.json</c>: a cache index of immutable audio assets
/// plus one entry per rendered line. Two lines with identical text and voice
/// share an asset but keep distinct line records and timings. Every asset
/// records the file's SHA-256 so a cache hit verifies the bytes it reuses.
/// </summary>
public sealed class VoiceManifestStore
{
    public const string DirectoryName = "voice";
    public const string FileName = "manifest.json";
    public const int SchemaVersion = 3;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;

    public VoiceManifestStore(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    public string Path => System.IO.Path.Combine(_projectDirectory, DirectoryName, FileName);

    /// <summary>Reads the manifest; a missing file is an empty manifest.</summary>
    /// <exception cref="InvalidDataException">The file is malformed or inconsistent.</exception>
    public async Task<VoiceManifest> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            return VoiceManifest.Empty;
        }

        StoredDocument document;
        try
        {
            document = JsonSerializer.Deserialize<StoredDocument>(
                    await File.ReadAllTextAsync(Path, cancellationToken).ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Voice manifest '{Path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Voice manifest '{Path}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Voice manifest '{Path}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        var assets = document.Assets ?? Array.Empty<VoiceAssetRecord>();
        var lines = document.Lines ?? Array.Empty<VoiceLineRecord>();
        var cacheKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets)
        {
            ArgumentNullException.ThrowIfNull(asset);
            if (string.IsNullOrWhiteSpace(asset.CacheKey) || !cacheKeys.Add(asset.CacheKey))
            {
                throw new InvalidDataException(
                    $"Voice manifest '{Path}' repeats or lacks a cache key.");
            }

            if (asset.ContentHash is not { Length: 64 })
            {
                throw new InvalidDataException(
                    $"Voice manifest '{Path}' has an invalid content hash for asset "
                    + $"'{asset.CacheKey}'.");
            }
        }

        var lineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            ArgumentNullException.ThrowIfNull(line);
            if (string.IsNullOrWhiteSpace(line.LineId)
                || !lineIds.Add(LineKey(line.EpisodeId, line.LineId)))
            {
                throw new InvalidDataException(
                    $"Voice manifest '{Path}' repeats or lacks a line id in episode "
                    + $"'{line.EpisodeId}'.");
            }

            if (!cacheKeys.Contains(line.CacheKey))
            {
                throw new InvalidDataException(
                    $"Voice manifest '{Path}' has no asset for line '{line.LineId}'.");
            }
        }

        return new VoiceManifest { Assets = assets, Lines = lines };
    }

    /// <summary>Rewrites the manifest with assets and lines in stable order.</summary>
    public async Task SaveAsync(
        IEnumerable<VoiceAssetRecord> assets,
        IEnumerable<VoiceLineRecord> lines,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(lines);

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var orderedAssets = assets
            .OrderBy(asset => asset.CacheKey, StringComparer.Ordinal)
            .ToArray();
        var orderedLines = lines
            .OrderBy(line => line.EpisodeId, StringComparer.Ordinal)
            .ThenBy(line => line.LineId, StringComparer.Ordinal)
            .ToArray();
        var document = new StoredDocument(SchemaVersion, orderedAssets, orderedLines);
        var temporary = $"{Path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(
                temporary,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, Path, overwrite: true);
    }

    /// <summary>The stable key of one line within its episode.</summary>
    public static string LineKey(string? episodeId, string lineId) =>
        $"{episodeId ?? string.Empty}\u001f{lineId}";

    private sealed record StoredDocument(
        int SchemaVersion,
        IReadOnlyList<VoiceAssetRecord>? Assets,
        IReadOnlyList<VoiceLineRecord>? Lines);
}
