using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>The ordered stages that turn an episode brief into a draft.</summary>
public enum GenerationStageKind
{
    /// <summary>Generate the structured outline.</summary>
    Outline,

    /// <summary>Derive the scene plan from an approved outline.</summary>
    ScenePlan,

    /// <summary>Generate one scene's prose from its plan entry.</summary>
    SceneGeneration,

    /// <summary>Assemble generated scenes into one deterministic draft.</summary>
    Assembly,

    /// <summary>Generate the outline and the scene beats that guide drafting.</summary>
    Plan,

    /// <summary>Expand the plan into the episode prose.</summary>
    Draft,
}

/// <summary>
/// The plan stage's artifacts plus the provenance needed to reproduce and audit
/// that exact request. The draft stage returns <see cref="EpisodeDraft"/>, which
/// already carries its own provenance.
/// </summary>
public sealed record EpisodePlanStageResult(
    EpisodeArtifacts Artifacts,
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

    /// <summary>Selected provider's locality, from the service's selection metadata.</summary>
    public string? ProviderLocality { get; init; }

    /// <summary>Why the service selected this provider and model.</summary>
    public string? SelectionReason { get; init; }

    /// <summary>Selection objective recorded by the service, if any.</summary>
    public string? SelectionPolicy { get; init; }

    public double? SelectionScore { get; init; }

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
        DateTimeOffset now) =>
        ForStage(
            GenerationStageKind.Plan,
            result,
            messages,
            promptVersion,
            target,
            parameters,
            now,
            new[]
            {
                StoryForge.ShortDrama.Artifacts.ArtifactTypes.Outline,
                StoryForge.ShortDrama.Artifacts.ArtifactTypes.Scene,
            });

    /// <summary>Builds provenance for one typed generation stage.</summary>
    public static GenerationStageProvenance ForStage(
        GenerationStageKind stage,
        InferenceResult result,
        IReadOnlyList<ChatMessage> messages,
        string promptVersion,
        InferenceTarget? target,
        GenerationParameters parameters,
        DateTimeOffset now,
        IReadOnlyList<string>? artifactTypes = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);
        ArgumentNullException.ThrowIfNull(parameters);

        return new GenerationStageProvenance
        {
            Stage = stage,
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
            ProviderLocality = MetadataText(result, "provider_locality"),
            SelectionReason = MetadataText(result, "selection_reason"),
            SelectionScore = MetadataNumber(result, "selection_score"),
            SelectionPolicy = MetadataText(result, "selection_policy"),
            DurationMs = result.LatencyMs,
            CreatedAt = result.CreatedAt ?? now,
            ArtifactTypes = artifactTypes ?? Array.Empty<string>(),
        };
    }

    private static string? MetadataText(InferenceResult result, string key) =>
        result.Metadata.TryGetValue(key, out var value)
        && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? MetadataNumber(InferenceResult result, string key) =>
        result.Metadata.TryGetValue(key, out var value)
        && value.ValueKind is JsonValueKind.Number
        && value.TryGetDouble(out var number)
            ? number
            : null;

    /// <summary>Builds provenance for a completed streaming stage.</summary>
    public static GenerationStageProvenance ForCompletedStage(
        GenerationStageKind stage,
        EpisodeDraft draft,
        string promptVersion,
        IReadOnlyList<string> artifactTypes)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);
        ArgumentNullException.ThrowIfNull(artifactTypes);

        if (string.IsNullOrWhiteSpace(draft.PromptHash))
        {
            throw new ArgumentException(
                "A completed stage requires the prompt hash recorded on its draft.",
                nameof(draft));
        }

        return new GenerationStageProvenance
        {
            Stage = stage,
            PromptVersion = promptVersion,
            PromptHash = draft.PromptHash,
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
            ArtifactTypes = artifactTypes,
        };
    }

    /// <summary>Builds provenance for a deterministic local stage.</summary>
    public static GenerationStageProvenance ForDeterministic(
        GenerationStageKind stage,
        string promptVersion,
        string promptHash,
        DateTimeOffset now,
        IReadOnlyList<string> artifactTypes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptHash);
        ArgumentNullException.ThrowIfNull(artifactTypes);

        var name = stage.ToString().ToLowerInvariant();
        return new GenerationStageProvenance
        {
            Stage = stage,
            PromptVersion = promptVersion,
            PromptHash = promptHash,
            RequestId = $"local-{name}",
            ProviderId = "local",
            ModelId = "deterministic",
            FinishReason = FinishReason.Stop,
            CreatedAt = now,
            ArtifactTypes = artifactTypes,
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
    public Task<EpisodePlanStageResult> PlanAsync(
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
    public async Task<EpisodeDraft?> DraftAsync(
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

        return draft;
    }
}
