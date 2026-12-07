using System.Runtime.CompilerServices;
using StoryForge.Core.Context;
using StoryForge.Core.Episodes;

namespace StoryForge.Tests.TestDoubles;

internal sealed class FakeDraftingService : IEpisodeDraftingService
{
    private readonly IEnumerable<EpisodeDraftEvent> _events;
    private readonly IEnumerable<EpisodeDraftEvent> _repairEvents;
    private readonly Queue<IEnumerable<EpisodeDraftEvent>> _repairEventSets;
    private readonly Exception? _draftFailure;
    private readonly Exception? _repairFailure;

    public FakeDraftingService(
        IEnumerable<EpisodeDraftEvent> events,
        IEnumerable<EpisodeDraftEvent>? repairEvents = null,
        Exception? repairFailure = null,
        IEnumerable<IEnumerable<EpisodeDraftEvent>>? repairEventSets = null,
        Exception? draftFailure = null)
    {
        _events = events;
        _repairEvents = repairEvents ?? Array.Empty<EpisodeDraftEvent>();
        _repairEventSets = new Queue<IEnumerable<EpisodeDraftEvent>>(
            repairEventSets ?? Array.Empty<IEnumerable<EpisodeDraftEvent>>());
        _draftFailure = draftFailure;
        _repairFailure = repairFailure;
    }

    public int DraftCallCount { get; private set; }

    public int RepairCallCount { get; private set; }

    public EpisodeBrief? LastBrief { get; private set; }

    public EpisodeArtifacts? LastPlan { get; private set; }

    public InferenceTarget? LastTarget { get; private set; }

    public EpisodeContextBundle? LastContext { get; private set; }

    public EpisodeBrief? LastRepairBrief { get; private set; }

    public EpisodeArtifacts? LastRepairPlan { get; private set; }

    public EpisodeDraft? LastRepairPreviousDraft { get; private set; }

    public IReadOnlyList<string> LastRepairFindings { get; private set; } = Array.Empty<string>();

    public InferenceTarget? LastRepairTarget { get; private set; }

    public EpisodeContextBundle? LastRepairContext { get; private set; }

    public async IAsyncEnumerable<EpisodeDraftEvent> DraftAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        DraftCallCount++;
        LastBrief = brief;
        LastPlan = plan;
        LastTarget = target;
        LastContext = context;

        if (_draftFailure is not null)
        {
            throw _draftFailure;
        }

        foreach (var draftEvent in _events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return draftEvent;
            await Task.Yield();
        }
    }

    public async IAsyncEnumerable<EpisodeDraftEvent> RepairAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        EpisodeDraft previousDraft,
        IReadOnlyList<string> findings,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        RepairCallCount++;
        LastRepairBrief = brief;
        LastRepairPlan = plan;
        LastRepairPreviousDraft = previousDraft;
        LastRepairFindings = findings.ToArray();
        LastRepairTarget = target;
        LastRepairContext = context;

        if (_repairFailure is not null)
        {
            throw _repairFailure;
        }

        var events = _repairEventSets.Count > 0
            ? _repairEventSets.Dequeue()
            : _repairEvents;

        foreach (var draftEvent in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return draftEvent;
            await Task.Yield();
        }
    }
}
