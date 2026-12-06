using System.Runtime.CompilerServices;
using StoryForge.Core.Episodes;

namespace StoryForge.Tests.TestDoubles;

internal sealed class FakeDraftingService(IEnumerable<EpisodeDraftEvent> events) : IEpisodeDraftingService
{
    public EpisodeBrief? LastBrief { get; private set; }

    public InferenceTarget? LastTarget { get; private set; }

    public async IAsyncEnumerable<EpisodeDraftEvent> DraftAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        LastBrief = brief;
        LastTarget = target;
        foreach (var draftEvent in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return draftEvent;
            await Task.Yield();
        }
    }
}
