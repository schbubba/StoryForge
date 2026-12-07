using StoryForge.Core.Context;
using StoryForge.Core.Episodes;

namespace StoryForge.Tests.TestDoubles;

internal sealed class FakePlanningService : IEpisodePlanningService
{
    private readonly GenerationStageResult<EpisodeArtifacts> _plan;
    private readonly Exception? _failure;

    public FakePlanningService(
        EpisodeArtifacts? plan = null,
        Exception? failure = null)
    {
        _plan = SampleData.PlanStage(plan);
        _failure = failure;
    }

    public int PlanCallCount { get; private set; }

    public EpisodeBrief? LastBrief { get; private set; }

    public InferenceTarget? LastTarget { get; private set; }

    public EpisodeContextBundle? LastContext { get; private set; }

    public Task<GenerationStageResult<EpisodeArtifacts>> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        PlanCallCount++;
        LastBrief = brief;
        LastTarget = target;
        LastContext = context;

        return _failure is null
            ? Task.FromResult(_plan)
            : Task.FromException<GenerationStageResult<EpisodeArtifacts>>(_failure);
    }
}
