using InferencePlatform.Contracts.Models;
using StoryForge.Core.Context;

namespace StoryForge.Core.Episodes;

/// <summary>The ordered stages that turn an episode brief into a draft.</summary>
public enum GenerationStageKind
{
    /// <summary>Generate the outline and the scene beats that guide drafting.</summary>
    Plan,

    /// <summary>Expand the plan into the episode prose.</summary>
    Draft,
}

/// <summary>
/// The typed result of one generation stage: its output artifact plus the
/// provenance needed to reproduce and audit that exact request.
/// </summary>
public sealed record GenerationStageResult<T>(
    GenerationStageKind Stage,
    T Output,
    GenerationStageProvenance Provenance);

/// <summary>
/// Provenance for one stage artifact. Every stage records the prompt template
/// version and hash, the request and provider selection, and engine details when
/// reported, so changing one stage's prompt cannot silently relabel another.
/// </summary>
public sealed record GenerationStageProvenance
{
    public required GenerationStageKind Stage { get; init; }

    /// <summary>Identifier of the stage prompt template.</summary>
    public required string PromptVersion { get; init; }

    /// <summary>SHA-256 of the assembled stage prompt, lowercase hex.</summary>
    public required string PromptHash { get; init; }

    public required string RequestId { get; init; }

    public required string ProviderId { get; init; }

    public required string ModelId { get; init; }

    public required FinishReason FinishReason { get; init; }

    public TokenUsage? Usage { get; init; }

    public string? RequestedProviderId { get; init; }

    public string? RequestedModelId { get; init; }

    public int? RequestedMaxTokens { get; init; }

    public double? Temperature { get; init; }

    public int? Seed { get; init; }

    public double? DurationMs { get; init; }

    public double? FirstTokenMs { get; init; }

    public string? ProviderVersion { get; init; }

    public string? Backend { get; init; }

    public string? Device { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Artifact types produced by this stage, such as <c>outline</c>.</summary>
    public IReadOnlyList<string> ArtifactTypes { get; init; } = Array.Empty<string>();

    /// <summary>Builds the provenance for the non-streaming planning stage.</summary>
    public static GenerationStageProvenance ForPlan(
        InferenceResult result,
        IReadOnlyList<ChatMessage> messages,
        string promptVersion,
        InferenceTarget? target,
        GenerationParameters parameters,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);
        ArgumentNullException.ThrowIfNull(parameters);

        return new GenerationStageProvenance
        {
            Stage = GenerationStageKind.Plan,
            PromptVersion = promptVersion,
            PromptHash = EpisodePromptBuilder.ComputeHash(messages),
            RequestId = result.RequestId,
            ProviderId = result.ProviderId,
            ModelId = result.ModelId,
            FinishReason = result.FinishReason,
            Usage = result.Usage,
            RequestedProviderId = target?.ProviderId,
            RequestedModelId = target?.ModelId,
            RequestedMaxTokens = parameters.MaxTokens,
            Temperature = parameters.Temperature,
            Seed = parameters.Seed,
            DurationMs = result.LatencyMs,
            CreatedAt = result.CreatedAt ?? now,
            ArtifactTypes = new[]
            {
                StoryForge.Core.Artifacts.ArtifactTypes.Outline,
                StoryForge.Core.Artifacts.ArtifactTypes.Scene,
            },
        };
    }

    /// <summary>Builds the provenance for a completed draft stage.</summary>
    public static GenerationStageProvenance ForDraft(
        EpisodeDraft draft,
        string promptVersion)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);

        if (string.IsNullOrWhiteSpace(draft.PromptHash))
        {
            throw new ArgumentException(
                "A draft stage requires the prompt hash that produced the draft.",
                nameof(draft));
        }

        return new GenerationStageProvenance
        {
            Stage = GenerationStageKind.Draft,
            PromptVersion = promptVersion,
            PromptHash = draft.PromptHash!,
            RequestId = draft.RequestId,
            ProviderId = draft.ProviderId,
            ModelId = draft.ModelId,
            FinishReason = draft.FinishReason,
            Usage = draft.Usage,
            RequestedProviderId = draft.RequestedProviderId,
            RequestedModelId = draft.RequestedModelId,
            RequestedMaxTokens = draft.RequestedMaxTokens,
            Temperature = draft.Temperature,
            Seed = draft.Seed,
            DurationMs = draft.DurationMs,
            FirstTokenMs = draft.FirstTokenMs,
            ProviderVersion = draft.ProviderVersion,
            Backend = draft.Backend,
            Device = draft.Device,
            CreatedAt = draft.CreatedAt,
            ArtifactTypes = new[]
            {
                StoryForge.Core.Artifacts.ArtifactTypes.EpisodeDraft,
            },
        };
    }
}

/// <summary>
/// Runs the ordered planning and drafting stages. The plan stage is complete
/// before drafting starts; cancellation is checked between stages so a stopped
/// run never begins the next request.
/// </summary>
public sealed class EpisodeGenerationPipeline
{
    private readonly IEpisodePlanningService _planning;
    private readonly IEpisodeDraftingService _drafting;

    public EpisodeGenerationPipeline(
        IEpisodePlanningService planning,
        IEpisodeDraftingService drafting)
    {
        ArgumentNullException.ThrowIfNull(planning);
        ArgumentNullException.ThrowIfNull(drafting);

        _planning = planning;
        _drafting = drafting;
    }

    /// <summary>Runs the plan stage and returns its artifacts and provenance.</summary>
    public Task<GenerationStageResult<EpisodeArtifacts>> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target,
        EpisodeContextBundle? context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _planning.PlanAsync(brief, target, context, cancellationToken);
    }

    /// <summary>
    /// Runs the draft stage, copying deltas to <paramref name="onDelta"/> when
    /// supplied. Returns null only when the stream ends without a completed draft.
    /// </summary>
    public async Task<GenerationStageResult<EpisodeDraft>?> DraftAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        InferenceTarget? target,
        EpisodeContextBundle? context,
        Func<string, ValueTask>? onDelta,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(plan);

        cancellationToken.ThrowIfCancellationRequested();

        EpisodeDraft? draft = null;
        await foreach (var draftEvent in _drafting
            .DraftAsync(brief, plan, target, context, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            switch (draftEvent)
            {
                case EpisodeDraftDelta delta when onDelta is not null:
                    await onDelta(delta.Text).ConfigureAwait(false);
                    break;

                case EpisodeDraftDelta:
                    break;

                case EpisodeDraftCompleted completed:
                    draft = completed.Draft;
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unhandled draft event {draftEvent.GetType().Name}.");
            }
        }

        return draft is null
            ? null
            : new GenerationStageResult<EpisodeDraft>(
                GenerationStageKind.Draft,
                draft,
                GenerationStageProvenance.ForDraft(draft, EpisodePromptBuilder.Version));
    }
}
