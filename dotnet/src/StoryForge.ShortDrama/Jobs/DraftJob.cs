using InferencePlatform.Contracts.Models;

namespace StoryForge.ShortDrama.Jobs;

/// <summary>The durable lifecycle of a background production job.</summary>
public enum JobStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>The state of one stage inside a job.</summary>
public enum JobStageStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>The ordered work a draft job performs.</summary>
public enum JobStageKind
{
    Plan,
    Draft,
    Qa,
}

/// <summary>Whether a job's artifact was selected for expensive QA review.</summary>
public enum QaSampleStatus
{
    NotSampled,
    Pending,
    Completed,
    Failed,
}

/// <summary>One checkpointed stage and its last error, if any.</summary>
public sealed record JobStage
{
    public required JobStageKind Kind { get; init; }

    public required JobStageStatus Status { get; init; }

    public DateTimeOffset? StartedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public string? Error { get; init; }

    /// <summary>Tokens and cost for this stage, once it has produced usage.</summary>
    public TokenUsage? Usage { get; init; }

    public static JobStage Pending(JobStageKind kind) => new()
    {
        Kind = kind,
        Status = JobStageStatus.Pending,
    };
}

/// <summary>
/// A durable draft job. The brief is stored as JSON at creation so resuming
/// never depends on a file that may have changed since the job started.
/// </summary>
public sealed record DraftJob
{
    public const int CurrentSchemaVersion = 1;
    public const int IdMaxLength = 100;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string Id { get; init; }

    public required string ProjectId { get; init; }

    public string? EpisodeId { get; init; }

    public required string BriefPath { get; init; }

    /// <summary>The brief exactly as it was read when the job was created.</summary>
    public required string BriefJson { get; init; }

    public required JobStatus Status { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }

    public IReadOnlyList<JobStage> Stages { get; init; } = Array.Empty<JobStage>();

    /// <summary>Set when this job belongs to a batch.</summary>
    public string? BatchId { get; init; }

    /// <summary>Whether this job's artifact was selected for expensive QA review.</summary>
    public QaSampleStatus QaSampleStatus { get; init; } = QaSampleStatus.NotSampled;

    /// <summary>Why the sampling plan selected or skipped this job.</summary>
    public string? QaSampleReason { get; init; }

    /// <summary>Why the sampled review failed, if it did.</summary>
    public string? QaSampleError { get; init; }

    /// <summary>The durable plan-stage directory, once the plan stage completes.</summary>
    public string? PlanDirectory { get; init; }

    /// <summary>The durable draft record id, once the draft stage completes.</summary>
    public string? RecordId { get; init; }

    /// <summary>The durable draft directory, once the draft stage completes.</summary>
    public string? DraftDirectory { get; init; }

    /// <summary>The deterministic QA report written for the completed draft.</summary>
    public string? QaReportPath { get; init; }

    /// <summary>A cancellation request recorded by another command.</summary>
    public bool CancelRequested { get; init; }

    /// <summary>Tokens across completed stages.</summary>
    public TokenUsage TotalUsage => Stages.Aggregate(
        new TokenUsage(),
        (total, stage) => stage.Usage is null
            ? total
            : new TokenUsage
            {
                PromptTokens = total.PromptTokens + stage.Usage.PromptTokens,
                CompletionTokens = total.CompletionTokens + stage.Usage.CompletionTokens,
                TotalTokens = total.TotalTokens + stage.Usage.TotalTokens,
                EstimatedCostUsd = total.EstimatedCostUsd is not null
                    && stage.Usage.EstimatedCostUsd is not null
                        ? total.EstimatedCostUsd + stage.Usage.EstimatedCostUsd
                        : null,
                PricingModel = stage.Usage.PricingModel ?? total.PricingModel,
            });

    /// <summary>Unknown when any completed stage lacked pricing, never zero.</summary>
    public double? EstimatedCostUsd
    {
        get
        {
            var priced = Stages
                .Where(stage => stage.Usage is not null)
                .Select(stage => stage.Usage!)
                .ToArray();
            return priced.Length > 0
                && priced.All(usage => usage.EstimatedCostUsd is not null)
                    ? priced.Sum(usage => usage.EstimatedCostUsd!.Value)
                    : null;
        }
    }

    public string? PricingModel => string.Join(
        ",",
        Stages.Select(stage => stage.Usage?.PricingModel)
            .Where(model => !string.IsNullOrWhiteSpace(model))
            .Distinct()
            .OrderBy(model => model)) is { Length: > 0 } models
        ? models
        : null;

    public string? Error { get; init; }

    /// <summary>Completed stages as a percentage, for status displays.</summary>
    public int Progress => Stages.Count == 0
        ? 0
        : (int)Math.Round(
            100.0 * Stages.Count(stage => stage.Status == JobStageStatus.Completed)
            / Stages.Count,
            MidpointRounding.AwayFromZero);

    /// <summary>The stage currently running, or null between stages.</summary>
    public JobStageKind? CurrentStage => Stages
        .FirstOrDefault(stage => stage.Status == JobStageStatus.Running)?.Kind;

    public JobStage Stage(JobStageKind kind) =>
        Stages.FirstOrDefault(stage => stage.Kind == kind)
        ?? throw new InvalidDataException($"Job '{Id}' has no {kind} stage.");

    public DraftJob SetStage(JobStage stage, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(stage);

        var stages = Stages
            .Select(current => current.Kind == stage.Kind ? stage : current)
            .ToArray();
        return this with
        {
            Stages = stages,
            UpdatedAt = now,
        };
    }

    public DraftJob SetStatus(JobStatus status, DateTimeOffset now, string? error = null) =>
        this with
        {
            Status = status,
            UpdatedAt = now,
            Error = error,
        };

    public static IReadOnlyList<JobStage> InitialStages() => new[]
    {
        JobStage.Pending(JobStageKind.Plan),
        JobStage.Pending(JobStageKind.Draft),
        JobStage.Pending(JobStageKind.Qa),
    };

    /// <summary>Validates a job read from disk or created by a caller.</summary>
    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Job uses schema {SchemaVersion}; this build reads {CurrentSchemaVersion}.");
        }

        if (string.IsNullOrWhiteSpace(Id)
            || Id.Length > IdMaxLength
            || Id is "." or ".."
            || Path.GetFileName(Id) != Id
            || Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidDataException($"Job id '{Id}' is not a valid file name.");
        }

        if (string.IsNullOrWhiteSpace(ProjectId))
        {
            throw new InvalidDataException($"Job '{Id}' has no project id.");
        }

        if (string.IsNullOrWhiteSpace(BriefPath) || string.IsNullOrWhiteSpace(BriefJson))
        {
            throw new InvalidDataException($"Job '{Id}' has no stored brief.");
        }

        if (Stages.Count != 3
            || !Stages.Select(stage => stage.Kind).OrderBy(kind => kind)
                .SequenceEqual(new[]
                {
                    JobStageKind.Plan,
                    JobStageKind.Draft,
                    JobStageKind.Qa,
                }))
        {
            throw new InvalidDataException(
                $"Job '{Id}' must contain exactly the plan, draft and QA stages.");
        }

        if (Status is JobStatus.Completed
            && Stages.Any(stage => stage.Status != JobStageStatus.Completed))
        {
            throw new InvalidDataException(
                $"Completed job '{Id}' has an incomplete stage.");
        }
    }
}
