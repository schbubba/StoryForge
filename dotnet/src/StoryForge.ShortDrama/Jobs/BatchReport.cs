namespace StoryForge.ShortDrama.Jobs;

/// <summary>The durable status of one episode in a batch.</summary>
public enum BatchItemStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>One episode entry in a persisted batch report.</summary>
public sealed record BatchReportItem
{
    public required string EpisodeId { get; init; }

    public required string BriefPath { get; init; }

    public string? JobId { get; init; }

    public BatchItemStatus Status { get; init; } = BatchItemStatus.Pending;

    public QaSampleStatus QaSampleStatus { get; init; } = QaSampleStatus.NotSampled;

    public string? QaSampleReason { get; init; }

    public string? QaSampleError { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// A durable batch report. It exists from the moment the manifest is read, so
/// an item that fails validation before a job is created is still recorded.
/// </summary>
public sealed record BatchReport
{
    public const int CurrentSchemaVersion = 1;
    public const int IdMaxLength = 100;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string Id { get; init; }

    public required string ProjectId { get; init; }

    public string? SeasonId { get; init; }

    public required int RequestedConcurrency { get; init; }

    public required int Concurrency { get; init; }

    public required string QaSamplePlan { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }

    public IReadOnlyList<BatchReportItem> Items { get; init; } = Array.Empty<BatchReportItem>();

    public BatchReportItem Item(string episodeId) =>
        Items.FirstOrDefault(item =>
            string.Equals(item.EpisodeId, episodeId, StringComparison.Ordinal))
        ?? throw new InvalidDataException(
            $"Batch '{Id}' has no item for episode '{episodeId}'.");

    public BatchReport SetItem(BatchReportItem item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);

        var items = Items
            .Select(current => string.Equals(
                current.EpisodeId,
                item.EpisodeId,
                StringComparison.Ordinal)
                ? item
                : current)
            .ToArray();
        return this with
        {
            Items = items,
            UpdatedAt = now,
        };
    }
}
