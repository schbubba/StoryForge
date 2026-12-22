using System.Text.Json;
using StoryForge.App.Web.Settings;

namespace StoryForge.App.Web.Workflows;

/// <summary>Starts one run from a package id, version and inputs.</summary>
public sealed record WorkflowRunStartRequestDto(
    string WorkflowId,
    string Version,
    JsonElement? Inputs,
    string? Provider,
    string? Model,
    string? ProjectId = null,
    IReadOnlyDictionary<string, string>? Connections = null,
    string? RequestKey = null);

/// <summary>The run that was queued, or the existing run for a repeated request key.</summary>
public sealed record WorkflowRunStartResponseDto(
    string RunId,
    string Status,
    string? RequestKey = null,
    bool Reused = false);

/// <summary>One run in a list.</summary>
public sealed record WorkflowRunSummaryDto(
    string RunId,
    string WorkflowId,
    string WorkflowVersion,
    string Status,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? ProjectId = null,
    string? InitiatedByUserId = null,
    string? ExecutingServiceIdentityId = null,
    string? ExecutingAgentId = null,
    string? ExecutingAgentName = null,
    int? ExecutingAgentInstructionRevision = null,
    string? ExecutingAgentInstructionSha256 = null,
    string? RequestKey = null);

/// <summary>One step attempt in a run.</summary>
public sealed record WorkflowRunStepDto(
    string StepId,
    int Attempt,
    string Status,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<string> Diagnostics,
    string? Provider,
    string? Model,
    string? RequestId,
    string? ServiceKind = null,
    string? ConnectionId = null,
    string? Operation = null,
    IReadOnlyList<DiagnosticOccurrenceDto>? DiagnosticEvents = null);

/// <summary>One step attempt with its timing and diagnostics.</summary>
public sealed record WorkflowRunAttemptDto(
    string StepId,
    int Attempt,
    string Status,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<string> Diagnostics,
    string? Provider,
    string? Model,
    string? RequestId,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? ServiceKind = null,
    string? ConnectionId = null,
    string? Operation = null,
    IReadOnlyList<DiagnosticOccurrenceDto>? DiagnosticEvents = null);

/// <summary>A refused retry with the run state that caused it.</summary>
public sealed record WorkflowRetryRefusedDto(string Error, string Status);

/// <summary>Every attempt of a run, oldest first.</summary>
public sealed record WorkflowRunStepsDto(
    string RunId,
    IReadOnlyList<WorkflowRunAttemptDto> Steps);

/// <summary>One recorded approval decision.</summary>
public sealed record WorkflowApprovalDto(
    string StepId,
    string Decision,
    string Actor,
    string? Note,
    DateTimeOffset DecidedAt,
    int Round);

/// <summary>A run with its steps and approvals.</summary>
public sealed record WorkflowRunDetailDto(
    string RunId,
    string WorkflowId,
    string WorkflowVersion,
    string Status,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<WorkflowRunStepDto> Steps,
    IReadOnlyList<WorkflowApprovalDto> Approvals,
    string? PendingStepId,
    string? PendingPrompt = null,
    IReadOnlyList<string>? PendingInputs = null,
    string? ProjectId = null,
    string? PackageHash = null,
    string? Provider = null,
    string? Model = null,
    IReadOnlyDictionary<string, string>? Connections = null,
    string? InitiatedByUserId = null,
    string? ExecutingServiceIdentityId = null,
    string? ExecutingAgentId = null,
    string? ExecutingAgentName = null,
    int? ExecutingAgentInstructionRevision = null,
    string? ExecutingAgentInstructionSha256 = null,
    string? RequestKey = null);

/// <summary>
/// One content-addressed step result. Outputs names the declared workflow
/// outputs whose source step produced it. Binary outputs are separate artifacts
/// of the same step; no storage path is exposed.
/// </summary>
public sealed record WorkflowRunArtifactDto(
    string StepId,
    int Attempt,
    string ArtifactId,
    string MediaType,
    long ByteLength,
    string Source,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Outputs);

/// <summary>One ordered event in a run.</summary>
public sealed record WorkflowRunEventDto(
    long Sequence,
    string Type,
    string Payload,
    DateTimeOffset CreatedAt);

/// <summary>Approves, rejects or requests changes to a waiting step.</summary>
public sealed record WorkflowDecisionRequestDto(
    string Decision,
    string? Actor,
    string? Note);
