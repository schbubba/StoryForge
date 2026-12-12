using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.ShortDrama.Drafts;

/// <summary>
/// Everything one drafting run produced, in a form that survives the process:
/// the brief, the final draft and its provenance, the lint result, which prompt
/// version produced it, and the attempts when a typed repair ran, including a
/// repair that produced no draft.
/// </summary>
public sealed record DraftRecord
{
    /// <summary>Version of this record shape, so old files stay readable.</summary>
    public const int CurrentSchemaVersion = 9;

    /// <summary>Artifact type recorded for an episode draft.</summary>
    public const string EpisodeDraftArtifactType = ArtifactTypes.EpisodeDraft;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Identifier of this record; also the directory name.</summary>
    public required string Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Prompt template version that produced the draft.</summary>
    public required string PromptVersion { get; init; }

    /// <summary>Project selected for a project-scoped draft; null in flat mode.</summary>
    public string? ProjectId { get; init; }

    /// <summary>Episode selected for a project-scoped draft, when one was chosen.</summary>
    public string? EpisodeId { get; init; }

    /// <summary>Type of artifact this record holds; new records are episode drafts.</summary>
    public string ArtifactType { get; init; } = EpisodeDraftArtifactType;

    /// <summary>
    /// This draft's own artifact family id when it was recorded in a project
    /// graph; absent for flat drafts and records written before schema 8.
    /// </summary>
    public string? ArtifactId { get; init; }

    /// <summary>Version of <see cref="ArtifactId"/>; absent without an artifact id.</summary>
    public int? ArtifactVersion { get; init; }

    /// <summary>Artifact this draft was generated from, when lineage was recorded.</summary>
    public string? ParentArtifactId { get; init; }

    /// <summary>Version of <see cref="ParentArtifactId"/>; absent without a parent.</summary>
    public int? ParentArtifactVersion { get; init; }

    /// <summary>
    /// Files written beside <c>record.json</c>, in artifact order. Empty for
    /// records written before schema 9; their draft text remains in
    /// <c>draft.textFile</c>.
    /// </summary>
    public IReadOnlyList<DraftRecordFile> Files { get; init; } = Array.Empty<DraftRecordFile>();

    public required EpisodeBrief Brief { get; init; }

    public required EpisodeDraft Draft { get; init; }

    public required LintReport Lint { get; init; }

    /// <summary>
    /// Per-attempt provenance when a typed repair or length expansion ran. Empty
    /// for runs that did not retry, including records written before attempts
    /// were recorded.
    /// </summary>
    public IReadOnlyList<DraftAttempt> Attempts { get; init; } = Array.Empty<DraftAttempt>();

    /// <summary>All attempts' tokens, so retries are not lost from the bill.</summary>
    public TokenUsage TotalUsage
    {
        get
        {
            var usages = Attempts
                .Select(attempt => attempt.Usage)
                .Where(usage => usage is not null)
                .Cast<TokenUsage>()
                .ToArray();
            if (usages.Length == 0)
            {
                return Draft.Usage ?? new TokenUsage();
            }
            return new TokenUsage
            {
                PromptTokens = usages.Sum(usage => usage.PromptTokens),
                CompletionTokens = usages.Sum(usage => usage.CompletionTokens),
                TotalTokens = usages.Sum(usage => usage.TotalTokens),
                EstimatedCostUsd = usages.All(usage => usage.EstimatedCostUsd is not null)
                    ? usages.Sum(usage => usage.EstimatedCostUsd!.Value)
                    : null,
                PricingModel = FormatPricingModels(usages),
            };
        }
    }

    private static string? FormatPricingModels(IEnumerable<TokenUsage> usages)
    {
        var models = usages
            .Select(usage => usage.PricingModel)
            .Where(model => !string.IsNullOrWhiteSpace(model))
            .Distinct()
            .OrderBy(model => model)
            .ToArray();
        return models.Length == 0 ? null : string.Join(",", models);
    }
}

/// <summary>
/// One content file named by a draft record. <see cref="ArtifactType"/> matches
/// the graph artifact type; <see cref="Scene"/> is one-based for scene files.
/// </summary>
public sealed record DraftRecordFile(
    string ArtifactType,
    string FileName,
    int? Scene = null);

/// <summary>
/// Compact, text-free metadata for one drafting attempt. A completed attempt has
/// provenance and a lint report; a failed repair has <see cref="Failure"/> instead.
/// Create one with <see cref="Completed"/> or <see cref="Failed"/>.
/// </summary>
public sealed record DraftAttempt
{
    private DraftAttempt()
    {
    }

    /// <summary>One-based attempt number; the first retry is attempt two.</summary>
    public required int Number { get; init; }

    /// <summary><c>initial</c>, <c>repair</c> or <c>expand</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>Prompt template version that produced this attempt.</summary>
    public required string PromptVersion { get; init; }

    public string? RequestId { get; init; }

    public string? ProviderId { get; init; }

    public string? ModelId { get; init; }

    public FinishReason? FinishReason { get; init; }

    public TokenUsage? Usage { get; init; }

    public string? PromptHash { get; init; }

    public LintReport? Lint { get; init; }

    /// <summary>
    /// Why the attempt produced no draft. Null for a completed attempt; set for
    /// a repair request that failed, so the fallback keeps its reason.
    /// </summary>
    public DraftAttemptFailure? Failure { get; init; }

    /// <summary>Metadata for an attempt that produced a draft.</summary>
    public static DraftAttempt Completed(
        int number,
        string kind,
        string promptVersion,
        EpisodeDraft draft,
        LintReport lint)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(lint);

        return new DraftAttempt
        {
            Number = number,
            Kind = kind,
            PromptVersion = promptVersion,
            RequestId = draft.RequestId,
            ProviderId = draft.ProviderId,
            ModelId = draft.ModelId,
            FinishReason = draft.FinishReason,
            Usage = draft.Usage,
            PromptHash = draft.PromptHash,
            Lint = lint,
        };
    }

    /// <summary>Metadata for a repair request that produced no draft.</summary>
    public static DraftAttempt Failed(
        int number,
        string kind,
        string promptVersion,
        DraftAttemptFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return new DraftAttempt
        {
            Number = number,
            Kind = kind,
            PromptVersion = promptVersion,
            Failure = failure,
        };
    }
}

/// <summary>
/// Why one repair request produced no usable draft: a stable classification
/// code shared with diagnostics, plus the underlying failure and any service
/// correlation fields.
/// </summary>
public sealed record DraftAttemptFailure
{
    /// <summary>The service reported an error or unusable response.</summary>
    public const string InferenceServiceCode = "inference_service";

    /// <summary>The request could not be completed over the network.</summary>
    public const string TransportCode = "transport";

    /// <summary>The service responded with unreadable JSON.</summary>
    public const string InvalidResponseCode = "invalid_response";

    /// <summary>The request failed for another reason.</summary>
    public const string RequestFailedCode = "request_failed";

    /// <summary>The repair stream ended without a completed draft.</summary>
    public const string IncompleteStreamCode = "incomplete_stream";

    private DraftAttemptFailure()
    {
    }

    /// <summary>Stable failure classification, for example <c>transport</c>.</summary>
    public required string Code { get; init; }

    /// <summary>Exception type name, or <c>IncompleteStream</c> when no draft arrived.</summary>
    public required string Type { get; init; }

    public required string Message { get; init; }

    /// <summary>Correlation id from the service, when it returned one.</summary>
    public string? RequestId { get; init; }

    /// <summary>Stable service error code, for example <c>model_not_found</c>.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>HTTP status of the failed service response, when there was one.</summary>
    public int? StatusCode { get; init; }

    public static DraftAttemptFailure Create(
        string code,
        string type,
        string message,
        string? requestId = null,
        string? errorCode = null,
        int? statusCode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(message);

        return new DraftAttemptFailure
        {
            Code = code,
            Type = type,
            Message = message,
            RequestId = requestId,
            ErrorCode = errorCode,
            StatusCode = statusCode,
        };
    }

    /// <summary>A repair stream that ended before a completed draft arrived.</summary>
    public static DraftAttemptFailure IncompleteStream() => Create(
        IncompleteStreamCode,
        "IncompleteStream",
        "The repair stream ended without a completed draft.");
}
