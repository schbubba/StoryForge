using System.Text.Json;

namespace StoryForge.App;

/// <summary>One episode brief in a batch manifest.</summary>
public sealed record BatchBrief(string EpisodeId, string BriefPath);

/// <summary>
/// A batch manifest names the episodes to produce and the brief file for each.
/// Brief paths are relative to the manifest unless they are already absolute.
/// </summary>
public sealed record BatchManifest(string? SeasonId, IReadOnlyList<BatchBrief> Briefs)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads and validates a manifest, resolving brief paths beside it.</summary>
    public static async Task<BatchManifest> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var manifestPath = Path.GetFullPath(path);
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException(
                $"No batch manifest exists at '{manifestPath}'.", manifestPath);
        }

        FileBatchManifest? parsed;
        try
        {
            var json = await File.ReadAllTextAsync(manifestPath, cancellationToken)
                .ConfigureAwait(false);
            parsed = JsonSerializer.Deserialize<FileBatchManifest>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read batch manifest '{manifestPath}': {exception.Message}",
                exception);
        }

        if (parsed is null || parsed.Briefs is null || parsed.Briefs.Count == 0)
        {
            throw new InvalidDataException(
                $"Batch manifest '{manifestPath}' must list at least one brief.");
        }

        var directory = Path.GetDirectoryName(manifestPath)!;
        var briefs = new List<BatchBrief>(parsed.Briefs.Count);
        var episodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in parsed.Briefs)
        {
            if (entry is null
                || string.IsNullOrWhiteSpace(entry.Episode)
                || string.IsNullOrWhiteSpace(entry.Brief))
            {
                throw new InvalidDataException(
                    "Every batch brief needs a non-empty 'episode' and 'brief'.");
            }

            var episode = entry.Episode.Trim();
            if (!episodes.Add(episode))
            {
                throw new InvalidDataException(
                    $"Batch manifest '{manifestPath}' lists episode '{episode}' twice.");
            }

            var briefPath = Path.IsPathRooted(entry.Brief)
                ? Path.GetFullPath(entry.Brief)
                : Path.GetFullPath(Path.Combine(directory, entry.Brief));
            briefs.Add(new BatchBrief(episode, briefPath));
        }

        return new BatchManifest(
            string.IsNullOrWhiteSpace(parsed.Season) ? null : parsed.Season.Trim(),
            briefs);
    }

    private sealed record FileBatchManifest(string? Season, List<FileBatchBrief?>? Briefs);

    private sealed record FileBatchBrief(string? Episode, string? Brief);
}
