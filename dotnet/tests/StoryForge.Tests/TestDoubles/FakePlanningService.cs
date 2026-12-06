using StoryForge.Core.Episodes;

namespace StoryForge.Tests.TestDoubles;

internal sealed class FakePlanningService : IEpisodePlanningService
{
    private readonly EpisodeArtifacts _plan;
    private readonly Exception? _failure;

    public FakePlanningService(
        EpisodeArtifacts? plan = null,
        Exception? failure = null)
    {
        _plan = plan ?? SampleData.Plan();
        _failure = failure;
    }

    public int PlanCallCount { get; private set; }

    public EpisodeBrief? LastBrief { get; private set; }

    public InferenceTarget? LastTarget { get; private set; }

    public Task<EpisodeArtifacts> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        CancellationToken cancellationToken = default)
    {
        PlanCallCount++;
        LastBrief = brief;
        LastTarget = target;

        return _failure is null
            ? Task.FromResult(_plan)
            : Task.FromException<EpisodeArtifacts>(_failure);
    }
}
