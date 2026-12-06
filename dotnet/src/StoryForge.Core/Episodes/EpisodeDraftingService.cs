using System.Runtime.CompilerServices;
using System.Text;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace StoryForge.Core.Episodes;

/// <summary>
/// Drafts an episode through the inference service, streaming text as it
/// arrives and reporting provenance from the terminal frame.
/// </summary>
/// <remarks>
/// The provider and model are not chosen here: the request leaves them unset so
/// the inference service selects a model from what is actually available. The
/// output budget comes from the brief's target length, so the service does not
/// stop at its own much smaller default before the episode is finished. No
/// retry, substitution or degradation happens in this layer; failures surface
/// unchanged so orchestration can decide.
/// </remarks>
public sealed class EpisodeDraftingService : IEpisodeDraftingService
{
    private readonly IInferenceServiceClient _client;
    private readonly EpisodePromptBuilder _promptBuilder;
    private readonly DraftingOptions _options;
    private readonly TimeProvider _clock;

    public EpisodeDraftingService(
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

    public async IAsyncEnumerable<EpisodeDraftEvent> DraftAsync(
        EpisodeBrief brief,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var messages = _promptBuilder.Build(brief);
        var parameters = new GenerationParameters
        {
            MaxTokens = _options.EstimateMaxTokens(brief),
            Temperature = _options.Temperature,
            Seed = _options.Seed,
        };

        var request = new InferenceRequest
        {
            Messages = messages,
            Parameters = parameters,
        };

        var text = new StringBuilder();
        string? providerId = null;
        string? modelId = null;
        var completed = false;

        await foreach (var streamEvent in _client
            .StreamAsync(request, cancellationToken)
            .ConfigureAwait(false))
        {
            providerId ??= streamEvent.ProviderId;
            modelId ??= streamEvent.ModelId;

            switch (streamEvent.Kind)
            {
                case StreamEventKind.Delta:
                    text.Append(streamEvent.Delta);
                    yield return new EpisodeDraftDelta(streamEvent.Delta);
                    break;

                case StreamEventKind.Done:
                    completed = true;
                    yield return new EpisodeDraftCompleted(new EpisodeDraft
                    {
                        Brief = brief,
                        Text = text.ToString(),
                        ProviderId = providerId ?? "unknown",
                        ModelId = modelId ?? "unknown",
                        RequestId = streamEvent.RequestId,
                        FinishReason = streamEvent.FinishReason ?? FinishReason.Unknown,
                        Usage = streamEvent.Usage,
                        RequestedMaxTokens = parameters.MaxTokens,
                        Temperature = parameters.Temperature,
                        Seed = parameters.Seed,
                        PromptHash = EpisodePromptBuilder.ComputeHash(messages),
                        CreatedAt = _clock.GetUtcNow(),
                    });
                    break;

                case StreamEventKind.Metadata:
                case StreamEventKind.Error:
                    // Metadata contributes only provenance above. An error frame
                    // is yielded by the client and then thrown as
                    // InferenceStreamException, so it never completes a draft.
                    break;
            }
        }

        if (!completed)
        {
            // The client guarantees a terminal event, but reporting success
            // without one would defeat that guarantee if it ever regressed.
            throw new InvalidOperationException(
                "The inference stream ended without a completed draft.");
        }
    }
}
