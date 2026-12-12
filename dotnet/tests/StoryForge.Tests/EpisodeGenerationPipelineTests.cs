using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeGenerationPipelineTests
{
    [Fact]
    public async Task Runs_plan_then_draft_with_distinct_stage_provenance()
    {
        var planning = new FakePlanningService();
        var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftDelta("Hello "),
            new EpisodeDraftCompleted(SampleData.Draft(SampleData.Brief())),
        });
        var pipeline = new EpisodeGenerationPipeline(planning, drafting);
        var deltas = new List<string>();

        var planStage = await pipeline.PlanAsync(SampleData.Brief(), null, null);
        var draft = await pipeline.DraftAsync(
            SampleData.Brief(),
            planStage.Artifacts,
            null,
            null,
            text =>
            {
                deltas.Add(text);
                return ValueTask.CompletedTask;
            });

        Assert.NotNull(draft);
        Assert.Equal(GenerationStageKind.Plan, planStage.Provenance.Stage);
        Assert.Equal(EpisodePromptBuilder.PlanVersion, planStage.Provenance.PromptVersion);
        Assert.Equal(new string('a', 64), planStage.Provenance.PromptHash);
        Assert.Equal("abc123", draft!.PromptHash);
        Assert.Equal(new[] { "Hello " }, deltas);
        Assert.Equal(1, planning.PlanCallCount);
        Assert.Equal(1, drafting.DraftCallCount);
    }

    [Fact]
    public async Task Stops_before_draft_when_cancelled_between_stages()
    {
        var planning = new FakePlanningService();
        var drafting = new FakeDraftingService(Array.Empty<EpisodeDraftEvent>());
        var pipeline = new EpisodeGenerationPipeline(planning, drafting);
        var planStage = await pipeline.PlanAsync(SampleData.Brief(), null, null);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            pipeline.DraftAsync(
                SampleData.Brief(),
                planStage.Artifacts,
                null,
                null,
                null,
                cancellation.Token));

        Assert.Equal(0, drafting.DraftCallCount);
    }

    [Fact]
    public async Task Returns_null_when_the_draft_stream_has_no_completion()
    {
        var pipeline = new EpisodeGenerationPipeline(
            new FakePlanningService(),
            new FakeDraftingService(new EpisodeDraftEvent[] { new EpisodeDraftDelta("Half") }));
        var planStage = await pipeline.PlanAsync(SampleData.Brief(), null, null);

        var draft = await pipeline.DraftAsync(
            SampleData.Brief(), planStage.Artifacts, null, null, null);

        Assert.Null(draft);
    }
}
