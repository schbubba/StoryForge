using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>The outline and the provenance needed to review and reproduce it.</summary>
public sealed record EpisodeOutlineStageResult(
    EpisodeOutline Outline,
    GenerationStageProvenance Provenance,
    IReadOnlyList<string> AllowedCharacterIds,
    IReadOnlyList<string> AllowedLocationIds,
    IReadOnlyList<string> AllowedProps);

/// <summary>Generates and validates a structured episode outline.</summary>
public interface IEpisodeOutlineService
{
    Task<EpisodeOutlineStageResult> GenerateAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Generates one structured outline through a non-streaming inference request.
/// The outline is parsed and validated before the approval gate can accept it.
/// </summary>
public sealed class EpisodeOutlineService : IEpisodeOutlineService
{
    private readonly IInferenceServiceClient _client;
    private readonly EpisodePromptBuilder _promptBuilder;
    private readonly DraftingOptions _options;
    private readonly TimeProvider _clock;

    public EpisodeOutlineService(
        IInferenceServiceClient client,
        EpisodePromptBuilder promptBuilder,
        DraftingOptions options,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(promptBuilder);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        options.Validate();

        _client = client;
        _promptBuilder = promptBuilder;
        _options = options;
        _clock = clock;
    }

    public async Task<EpisodeOutlineStageResult> GenerateAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var messages = _promptBuilder.BuildOutline(brief, context);
        var request = new InferenceRequest
        {
            Messages = messages,
            Model = target?.ModelId,
            Provider = target?.ProviderId,
            Selection = target?.SelectionCriteria,
            Parameters = new GenerationParameters
            {
                MaxTokens = _options.EstimatePlanMaxTokens(brief),
                Temperature = _options.Temperature,
                Seed = _options.Seed,
            },
        };

        var result = await _client.InferAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (result.FinishReason is not (FinishReason.Stop or FinishReason.Unknown))
        {
            throw new InvalidDataException(
                result.FinishReason == FinishReason.Length
                    ? "The episode outline stopped at the token limit; increase the output budget."
                    : $"The episode outline ended with finish reason {result.FinishReason}.");
        }

        var payload = result.Output.Structured is JsonElement structured
            ? structured.ValueKind == JsonValueKind.String
                ? structured.GetString()
                : structured.GetRawText()
            : result.Output.Text;

        var outline = EpisodeOutlineParser.Parse(
            payload ?? string.Empty,
            brief.MaxScenes);

        var characterIds = context?.Characters
            .Select(item => item.Character.Id)
            .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var locationIds = context?.Locations
            .Select(item => item.Location.Id)
            .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var propIds = context?.Locations
            .SelectMany(item => item.Location.Props)
            .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);

        outline.ValidateReferences(characterIds, locationIds, propIds);

        return new EpisodeOutlineStageResult(
            outline,
            GenerationStageProvenance.ForStage(
                GenerationStageKind.Outline,
                result,
                messages,
                EpisodePromptBuilder.OutlineVersion,
                target,
                request.Parameters,
                _clock.GetUtcNow(),
                new[] { ArtifactTypes.Outline }),
            characterIds.Order(StringComparer.Ordinal).ToArray(),
            locationIds.Order(StringComparer.Ordinal).ToArray(),
            propIds.Order(StringComparer.Ordinal).ToArray());
    }
}
