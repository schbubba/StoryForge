using StoryForge.App.Storage;

namespace StoryForge.App;

/// <summary>
/// Optional persistence hooks for a draft job. The plan hook runs after the plan
/// stage is durable; the draft hook runs after the record and graph identity are
/// durable. A resumed job supplies <see cref="ResumePlanDirectory"/> to skip the
/// completed plan stage.
/// </summary>
public sealed class DraftJobCheckpoint
{
    public string? ResumePlanDirectory { get; init; }

    public Func<StoredPlanStage, Task>? PlanCompleted { get; init; }

    public Func<StoredDraft, Task>? DraftCompleted { get; init; }
}
