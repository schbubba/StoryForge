using System.Globalization;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests.TestDoubles;

internal sealed class FakePlanningService : IEpisodePlanningService
{
    private readonly EpisodePlanStageResult _plan;
    private readonly Exception? _failure;
    private int _requestCount;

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

    public Task<EpisodePlanStageResult> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _requestCount);
        PlanCallCount = call;
        LastBrief = brief;
        LastTarget = target;
        LastContext = context;

        // Concurrent batch jobs share this fake and can reach the draft store
        // in the same clock tick; distinct request ids keep their directories
        // apart, as a real inference service would.
        var plan = _plan with
        {
            Provenance = _plan.Provenance with
            {
                RequestId = $"req_plan_{call.ToString(CultureInfo.InvariantCulture)}",
            },
        };

        return _failure is null
            ? Task.FromResult(plan)
            : Task.FromException<EpisodePlanStageResult>(_failure);
    }
}
