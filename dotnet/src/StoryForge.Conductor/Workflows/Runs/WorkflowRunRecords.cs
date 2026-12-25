using StoryForge.Core.Artifacts;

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
    string? ProjectId = null,
    string? PackageHash = null,
    string? PackageSnapshotPath = null,
    string? ConnectionsJson = null,
    string? InitiatedByUserId = null,
    string? ExecutingServiceIdentityId = null,
    string? ExecutingAgentId = null,
    string? ExecutingAgentName = null,
    int? ExecutingAgentInstructionRevision = null,
    string? ExecutingAgentInstructionSha256 = null,
    string? OrganizationId = null,
    string? RequestKey = null)
{
    /// <summary>
    /// The package directory to load for this run: the stored snapshot when it
    /// exists, otherwise the live package path of a run from before P4.2.
    /// </summary>
    public string ResolvedPackagePath =>
        !string.IsNullOrWhiteSpace(PackageSnapshotPath)
        && Directory.Exists(PackageSnapshotPath)
            ? PackageSnapshotPath
            : PackagePath;
}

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
    DateTimeOffset? FinishedAt,
    string? EvaluationJson = null,
    string? ServiceKind = null,
    string? ConnectionId = null,
    string? Operation = null);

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
    DateTimeOffset CreatedAt,
    string Slot = "");

/// <summary>
/// One project-owned artifact version, its producer and optional workflow origin.
/// </summary>
public sealed record ProjectArtifactRecord(
    string ProjectId,
    string ArtifactId,
    int Version,
    string ArtifactType,
    string Status,
    string? ContentHash,
    string? RunId,
    string? StepId,
    int? Attempt,
    DateTimeOffset CreatedAt,
    string MediaType,
    long ByteLength,
    string RelativePath,
    string ProducerKind = ArtifactProducerKinds.WorkflowStep,
    string? ReportGenerationId = null,
    string? FileName = null);

/// <summary>One recorded lineage edge between two artifact versions.</summary>
public sealed record ProjectArtifactEdgeRecord(
    string ProjectId,
    string ChildArtifactId,
    int ChildVersion,
    string ParentArtifactId,
    int ParentVersion,
    string Role);

/// <summary>One review decision for an artifact version.</summary>
public sealed record ArtifactDecisionRecord(
    string ProjectId,
    string ArtifactId,
    int Version,
    string Decision,
    string? Comment,
    string Actor,
    DateTimeOffset DecidedAt);

/// <summary>One revision request and the version it produced.</summary>
public sealed record ArtifactRevisionRecord(
    string RevisionId,
    string ProjectId,
    string ArtifactId,
    int SourceVersion,
    int ResultVersion,
    string Instruction,
    string Actor,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    string? DecidedBy,
    int? PreviousVersion);

/// <summary>The states one revision request can hold.</summary>
public static class ArtifactRevisionStatuses
{
    public const string Requested = "requested";

    public const string Accepted = "accepted";

    public const string Rejected = "rejected";

    public const string RolledBack = "rolled_back";
}

/// <summary>One human rating for an artifact version.</summary>
public sealed record ArtifactRatingRecord(
    long RatingId,
    int Score,
    string? Note,
    string Actor,
    DateTimeOffset CreatedAt);

/// <summary>One stored deterministic QA report.</summary>
public sealed record QaReportRecord(
    string ReportId,
    string ProjectId,
    string SummaryJson,
    DateTimeOffset CreatedAt);

/// <summary>One stored model judgment.</summary>
public sealed record QaJudgmentRecord(
    string JudgmentId,
    string ProjectId,
    string Model,
    string Result,
    DateTimeOffset CreatedAt);

/// <summary>One stored QA calibration.</summary>
public sealed record QaCalibrationRecord(
    string CalibrationId,
    double Value,
    string Actor,
    DateTimeOffset CreatedAt);

/// <summary>One stored human QA review.</summary>
public sealed record QaReviewRecord(
    string ReviewId,
    string Decision,
    string? Note,
    string Actor,
    DateTimeOffset CreatedAt);

/// <summary>One ordered run event.</summary>
public sealed record WorkflowRunEventRecord(
    long Sequence,
    string Type,
    string PayloadJson,
    DateTimeOffset CreatedAt);
