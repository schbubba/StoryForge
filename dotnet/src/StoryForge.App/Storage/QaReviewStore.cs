using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.App.Storage;

/// <summary>A review and where it was persisted.</summary>
public sealed record StoredQaReview(string Directory, string Path, QaReview Review);

/// <summary>
/// Stores append-only human reviews under <c>qa/reviews/</c>. Reviews never
/// overwrite each other; the newest decision for an artifact is the effective
/// one, and it only applies while the artifact hash still matches. A lock file
/// makes the sequence-number read-modify-write safe across processes.
/// </summary>
public sealed class QaReviewStore
{
    private const string ReviewsDirectoryName = "reviews";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DirectoryLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly TimeProvider _clock;
    private readonly TimeSpan _lockTimeout;

    public QaReviewStore(TimeProvider clock, TimeSpan? lockTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var timeout = lockTimeout ?? PathLock.DefaultTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lockTimeout));
        }

        _clock = clock;
        _lockTimeout = timeout;
    }

    public async Task<StoredQaReview> WriteAsync(
        string artifactDirectory,
        string artifactId,
        string contentHash,
        QaReviewDecision decision,
        string reviewer,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);

        var directory = Path.Combine(
            Path.GetFullPath(artifactDirectory), "qa", ReviewsDirectoryName);
        System.IO.Directory.CreateDirectory(directory);
        var gate = DirectoryLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var lease = await PathLock
                .AcquireDirectoryAsync(directory, _lockTimeout, cancellationToken)
                .ConfigureAwait(false);
            var existing = await ReadAllAsync(artifactDirectory, cancellationToken)
                .ConfigureAwait(false);
            var now = _clock.GetUtcNow();
            var review = QaReview.Create(
                artifactId,
                contentHash,
                decision,
                reviewer,
                now,
                notes,
                existing.Count == 0 ? 1 : existing.Max(stored => stored.Review.Sequence) + 1);
            var name = $"review-{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid():N}.json";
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
                        .SerializeAsync(stream, review, JsonOptions, cancellationToken)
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

            return new StoredQaReview(directory, path, review);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<StoredQaReview>> ReadAllAsync(
        string artifactDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);

        var directory = Path.Combine(
            Path.GetFullPath(artifactDirectory), "qa", ReviewsDirectoryName);
        if (!System.IO.Directory.Exists(directory))
        {
            return Array.Empty<StoredQaReview>();
        }

        var reviews = new List<StoredQaReview>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            reviews.Add(await ReadFileAsync(directory, path, cancellationToken)
                .ConfigureAwait(false));
        }

        return reviews
            .OrderBy(stored => stored.Review.Sequence)
            .ThenBy(stored => stored.Review.DecidedAt)
            .ThenBy(stored => stored.Path, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The newest decision for an artifact, even when its hash is stale.</summary>
    public async Task<StoredQaReview?> ReadLatestAsync(
        string artifactDirectory,
        string artifactId,
        CancellationToken cancellationToken = default)
    {
        var reviews = await ReadAllAsync(artifactDirectory, cancellationToken)
            .ConfigureAwait(false);
        return reviews.LastOrDefault(stored =>
            string.Equals(stored.Review.ArtifactId, artifactId, StringComparison.Ordinal));
    }

    /// <summary>The newest decision that applies to this exact content hash.</summary>
    public async Task<StoredQaReview?> ReadCurrentAsync(
        string artifactDirectory,
        string artifactId,
        string contentHash,
        CancellationToken cancellationToken = default)
    {
        var reviews = await ReadAllAsync(artifactDirectory, cancellationToken)
            .ConfigureAwait(false);
        return reviews.LastOrDefault(stored =>
            string.Equals(stored.Review.ArtifactId, artifactId, StringComparison.Ordinal)
            && string.Equals(stored.Review.ContentHash, contentHash, StringComparison.Ordinal));
    }

    private static async Task<StoredQaReview> ReadFileAsync(
        string directory,
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false);
            var review = JsonSerializer.Deserialize<QaReview>(json, JsonOptions)
                ?? throw new InvalidDataException($"QA review '{path}' is empty.");
            review.Validate();
            return new StoredQaReview(directory, path, review);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read QA review '{path}': {exception.Message}", exception);
        }
    }
}
