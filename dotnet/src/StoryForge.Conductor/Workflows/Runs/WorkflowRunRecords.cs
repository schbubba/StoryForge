namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>The states a run moves through. A job is a queued run.</summary>
public static class WorkflowRunStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string WaitingForApproval = "waiting_for_approval";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    /// <summary>A step that ran no work because its condition or a dependency skipped.</summary>
    public const string Skipped = "skipped";

    /// <summary>A step result that a change request made out of date; the step runs again.</summary>
    public const string Superseded = "superseded";

    /// <summary>True when the run will not change again.</summary>
    public static bool IsTerminal(string status) =>
        status is Succeeded or Failed or Cancelled;
}

/// <summary>One durable run record.</summary>
public sealed record WorkflowRunRecord(
    string RunId,
    string WorkflowId,
    string WorkflowVersion,
    string PackagePath,
    string Status,
    string? Provider,
    string? Model,
    string InputsJson,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? OutPath = null,
    string? ProjectId = null);

/// <summary>One attempt at one step.</summary>
public sealed record WorkflowRunStepRecord(
    string RunId,
    string StepId,
    int Attempt,
    string Status,
    string? OutputsJson,
    string? DiagnosticsJson,
    string? Provider,
    string? Model,
    string? RequestId,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);

/// <summary>One immutable approval decision for one round of one step.</summary>
public sealed record WorkflowApprovalRecord(
    string RunId,
    string StepId,
    string Decision,
    string Actor,
    string? Note,
    DateTimeOffset DecidedAt,
    int Round = 1);

/// <summary>
/// One content-addressed step result. The bytes live under the artifact
/// directory; the row records the hash and the step that produced them.
/// </summary>
public sealed record WorkflowArtifactRecord(
    string RunId,
    string StepId,
    int Attempt,
    string ArtifactId,
    string MediaType,
    string RelativePath,
    long ByteLength,
    string Source,
    DateTimeOffset CreatedAt);

/// <summary>One ordered run event.</summary>
public sealed record WorkflowRunEventRecord(
    long Sequence,
    string Type,
    string PayloadJson,
    DateTimeOffset CreatedAt);
