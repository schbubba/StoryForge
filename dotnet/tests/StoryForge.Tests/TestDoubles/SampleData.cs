using InferencePlatform.Contracts.Models;
using StoryForge.Core.Episodes;

namespace StoryForge.Tests.TestDoubles;

internal static class SampleData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 30, 0, TimeSpan.Zero);

    public static EpisodeBrief Brief(
        string title = "The Quiet Part",
        string premise = "A night-shift dispatcher takes a call from a voice she has not heard in eleven years.",
        string? tone = "Grounded and quietly tense.",
        EpisodeLength? length = null,
        IEnumerable<string>? constraints = null,
        IEnumerable<CastMember>? cast = null,
        IEnumerable<string>? bannedTerms = null,
        IEnumerable<string>? requiredMentions = null,
        int? maxScenes = null) =>
        EpisodeBrief.Create(
            title,
            premise,
            tone,
            length ?? new EpisodeLength(targetMinutes: 8),
            constraints ?? new[] { "No supernatural explanation." },
            cast,
            bannedTerms,
            requiredMentions,
            maxScenes);

    public static InferenceStreamEvent Metadata(
        string requestId = "req_9",
        string providerId = "mock",
        string modelId = "mock-7b") => new()
        {
            Kind = StreamEventKind.Metadata,
            RequestId = requestId,
            ProviderId = providerId,
            ModelId = modelId,
            ContractVersion = "1.0.0",
        };

    public static InferenceStreamEvent Delta(
        string text,
        int index = 0,
        string requestId = "req_9") => new()
        {
            Kind = StreamEventKind.Delta,
            RequestId = requestId,
            Delta = text,
            Index = index,
            ContractVersion = "1.0.0",
        };

    public static InferenceStreamEvent Done(
        string requestId = "req_9",
        FinishReason finishReason = FinishReason.Stop,
        int totalTokens = 42) => new()
        {
            Kind = StreamEventKind.Done,
            RequestId = requestId,
            FinishReason = finishReason,
            Usage = new TokenUsage
            {
                PromptTokens = totalTokens - 10,
                CompletionTokens = 10,
                TotalTokens = totalTokens,
            },
            ContractVersion = "1.0.0",
        };

    public static async IAsyncEnumerable<InferenceStreamEvent> Async(
        IEnumerable<InferenceStreamEvent> events)
    {
        foreach (var streamEvent in events)
        {
            await Task.Yield();
            yield return streamEvent;
        }
    }

    public static EpisodeArtifacts Plan() => new()
    {
        Outline = "Mara takes the call, follows the voice, and chooses what to say.",
        Scenes = new[]
        {
            "The switchboard hums while Mara watches the empty street.",
            "A voice from eleven years ago asks whether she kept the tape.",
        },
    };

    public static GenerationStageResult<EpisodeArtifacts> PlanStage(
        EpisodeArtifacts? plan = null) => new(
        GenerationStageKind.Plan,
        plan ?? Plan(),
        new GenerationStageProvenance
        {
            Stage = GenerationStageKind.Plan,
            PromptVersion = EpisodePromptBuilder.PlanVersion,
            PromptHash = new string('a', 64),
            RequestId = "req_plan",
            ProviderId = "mock",
            ModelId = "mock-7b",
            FinishReason = FinishReason.Stop,
            Usage = new TokenUsage
            {
                PromptTokens = 40,
                CompletionTokens = 30,
                TotalTokens = 70,
            },
            RequestedProviderId = "mock",
            RequestedModelId = "mock-7b",
            RequestedMaxTokens = 1680 + DraftingOptions.PlanOutlineTokens,
            Temperature = 0.7,
            Seed = 42,
            CreatedAt = Now,
            ArtifactTypes = new[] { "outline", "scene" },
        });

    public static string PlanJson() =>
        "{\"outline\":"
        + System.Text.Json.JsonSerializer.Serialize(Plan().Outline)
        + ",\"scenes\":"
        + System.Text.Json.JsonSerializer.Serialize(Plan().Scenes)
        + "}";

    public static InferenceResult PlanResult(string? text = null) => new()
    {
        RequestId = "req_plan",
        ProviderId = "mock",
        ModelId = "mock-7b",
        Output = new InferenceOutput { Text = text ?? PlanJson() },
        FinishReason = FinishReason.Stop,
        Usage = new TokenUsage
        {
            PromptTokens = 40,
            CompletionTokens = 30,
            TotalTokens = 70,
        },
        ContractVersion = "1.0.0",
    };

    public static EpisodeDraft Draft(EpisodeBrief brief) => new()
    {
        Brief = brief,
        Text = "The switchboard hums.",
        ProviderId = "mock",
        ModelId = "mock-7b",
        RequestId = "req_9",
        RequestedProviderId = "mock",
        RequestedModelId = "mock-7b",
        FinishReason = FinishReason.Stop,
        Usage = new TokenUsage { PromptTokens = 20, CompletionTokens = 5, TotalTokens = 25 },
        DurationMs = 12345.6,
        FirstTokenMs = 456.7,
        ProviderVersion = "2.3.0",
        Backend = "vulkan",
        Device = "cuda:0",
        RequestedMaxTokens = 1680,
        Temperature = 0.7,
        Seed = 42,
        PromptHash = "abc123",
        CreatedAt = Now,
    };
}
