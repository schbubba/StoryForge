using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.App.Storage;

/// <summary>A human rating and where it was persisted.</summary>
public sealed record StoredQaRating(string Directory, string Path, QaRating Rating);

/// <summary>
/// Stores hash-bound human ratings under <c>qa/ratings/</c>. This keeps ratings
/// separate from report JSON and works for both legacy drafts and outline-first
/// episodes, where no mutable <c>record.json</c> exists.
/// </summary>
public sealed class QaRatingStore
{
    private const string RatingsDirectoryName = "ratings";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly TimeProvider _clock;

    public QaRatingStore(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    public async Task<StoredQaRating> WriteAsync(
        string artifactDirectory,
        string artifactId,
        string contentHash,
        int score,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);

        var directory = Path.Combine(
            Path.GetFullPath(artifactDirectory), "qa", RatingsDirectoryName);
        System.IO.Directory.CreateDirectory(directory);
        var now = _clock.GetUtcNow();
        var rating = QaRating.Create(artifactId, contentHash, score, now, notes);
        var name = $"rating-{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid():N}.json";
        var path = Path.Combine(directory, name);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer
                    .SerializeAsync(stream, rating, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }

        return new StoredQaRating(directory, path, rating);
    }

    public async Task<IReadOnlyList<StoredQaRating>> ReadAllAsync(
        string artifactDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);

        var directory = Path.Combine(
            Path.GetFullPath(artifactDirectory), "qa", RatingsDirectoryName);
        if (!System.IO.Directory.Exists(directory))
        {
            return Array.Empty<StoredQaRating>();
        }

        var ratings = new List<StoredQaRating>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ratings.Add(await ReadFileAsync(directory, path, cancellationToken)
                .ConfigureAwait(false));
        }

        return ratings
            .OrderBy(stored => stored.Rating.RatedAt)
            .ThenBy(stored => stored.Path, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<StoredQaRating?> ReadLatestAsync(
        string artifactDirectory,
        string artifactId,
        string contentHash,
        CancellationToken cancellationToken = default)
    {
        var ratings = await ReadAllAsync(artifactDirectory, cancellationToken)
            .ConfigureAwait(false);
        return ratings.LastOrDefault(stored =>
            string.Equals(stored.Rating.ArtifactId, artifactId, StringComparison.Ordinal)
            && string.Equals(stored.Rating.ContentHash, contentHash, StringComparison.Ordinal));
    }

    private static async Task<StoredQaRating> ReadFileAsync(
        string directory,
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false);
            var rating = JsonSerializer.Deserialize<QaRating>(json, JsonOptions)
                ?? throw new InvalidDataException($"QA rating '{path}' is empty.");
            rating.Validate();
            return new StoredQaRating(directory, path, rating);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read QA rating '{path}': {exception.Message}", exception);
        }
    }
}
