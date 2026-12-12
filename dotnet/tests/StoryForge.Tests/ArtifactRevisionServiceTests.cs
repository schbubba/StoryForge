using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Revisions;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ArtifactRevisionServiceTests
{
    [Fact]
    public async Task Revision_sends_the_target_and_instruction_and_records_provenance()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = Result("  The switchboard hums, then answers.  "),
        };
        var service = new ArtifactRevisionService(
            client, new FixedTimeProvider(SampleData.Now));
        var target = Target();
        var instruction = "Make the ending less abrupt.";
        var reason = "The current ending reads as a cut.";

        var result = await service.ReviseAsync(
            target,
            "The switchboard hums.",
            instruction,
            reason,
            new InferenceTarget("mock", "mock-7b"));

        Assert.Equal("The switchboard hums, then answers.", result.Text);
        Assert.Equal(ArtifactContentHash.OfText(result.Text), result.ContentHash);
        Assert.Equal("mock", result.Provenance.ProviderId);
        Assert.Equal("mock-7b", result.Provenance.ModelId);
        Assert.Equal("req_revision", result.Provenance.RequestId);
        Assert.Equal(ArtifactRevisionPromptBuilder.Version, result.Provenance.PromptVersion);
        Assert.Equal(64, result.Provenance.PromptHash.Length);
        Assert.Equal(SampleData.Now, result.CreatedAt);

        var request = Assert.IsType<InferenceRequest>(client.LastInferenceRequest);
        Assert.Equal("mock", request.Provider);
        Assert.Equal("mock-7b", request.Model);
        Assert.Null(request.Parameters.Seed);
        Assert.Equal(0.2, request.Parameters.Temperature);
        Assert.Equal(
            ArtifactRevisionPromptBuilder.MaxTokensFor("The switchboard hums."),
            request.Parameters.MaxTokens);
        Assert.Contains(instruction, request.Messages[1].Content, StringComparison.Ordinal);
        Assert.Contains(reason, request.Messages[1].Content, StringComparison.Ordinal);
        Assert.Contains("The switchboard hums.", request.Messages[1].Content, StringComparison.Ordinal);
        Assert.Contains(target.ArtifactType, request.Messages[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revision_rejects_a_truncated_or_empty_response()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = Result("partial", FinishReason.Length),
        };
        var service = new ArtifactRevisionService(
            client, new FixedTimeProvider(SampleData.Now));

        var length = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.ReviseAsync(Target(), "The switchboard hums.", "Tighten.", "Pacing."));
        Assert.Contains("token limit", length.Message, StringComparison.Ordinal);

        client.InferenceResult = Result("   ");
        var empty = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.ReviseAsync(Target(), "The switchboard hums.", "Tighten.", "Pacing."));
        Assert.Contains("no artifact text", empty.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Output_budget_scales_with_the_target_but_stays_bounded()
    {
        Assert.InRange(
            ArtifactRevisionPromptBuilder.MaxTokensFor("short"),
            ArtifactRevisionPromptBuilder.MinTokens,
            ArtifactRevisionPromptBuilder.MaxTokens);
        var longTarget = string.Join(' ', Enumerable.Repeat("word", 10_000));
        Assert.Equal(
            ArtifactRevisionPromptBuilder.MaxTokens,
            ArtifactRevisionPromptBuilder.MaxTokensFor(longTarget));
    }

    private static ArtifactNode Target() => ArtifactNode.Create(
        "demo",
        new ArtifactRef("ep-1:episodeDraft", 1),
        ArtifactTypes.EpisodeDraft,
        ArtifactStatus.Approved,
        SampleData.Now,
        episodeId: "ep-1",
        recordId: "record-1",
        contentHash: new string('a', 64));

    private static InferenceResult Result(
        string text,
        FinishReason finishReason = FinishReason.Stop) => new()
    {
        RequestId = "req_revision",
        ProviderId = "mock",
        ModelId = "mock-7b",
        Output = new InferenceOutput { Text = text },
        FinishReason = finishReason,
        Usage = new TokenUsage
        {
            PromptTokens = 20,
            CompletionTokens = 10,
            TotalTokens = 30,
        },
        ContractVersion = "1.0.0",
    };
}
