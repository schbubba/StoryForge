using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;

namespace StoryForge.App;

/// <summary>
/// Loads the persisted story bible and hierarchy for one project episode and
/// assembles its drafting context.
/// </summary>
public sealed class EpisodeContextProvider
{
    private readonly SqliteProjectStore _store;
    private readonly EpisodeContextAssembler _assembler;

    public EpisodeContextProvider(
        SqliteProjectStore store,
        EpisodeContextAssembler assembler)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(assembler);

        _store = store;
        _assembler = assembler;
    }

    public async Task<EpisodeContextBundle> LoadAsync(
        EpisodeBrief brief,
        string projectId,
        Episode episode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(episode);

        var hierarchy = await _store
            .LoadHierarchyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var bible = await _store
            .LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        return _assembler.Assemble(brief, episode, hierarchy, bible);
    }
}
