using StoryForge.Core.Projects;

namespace StoryForge.App.Storage.Projects;

/// <summary>A resolved project, its optional episode, and its draft directory.</summary>
public sealed record ProjectWorkspace(StoredProject Project, Episode? Episode)
{
    /// <summary>Project-scoped draft records live beside the project database.</summary>
    public string DraftsDirectory => Path.Combine(Project.Directory, "drafts");
}

/// <summary>
/// Resolves a project id and optional episode id before a command runs.
/// Resolution reads the project first so an unknown selection cannot migrate a
/// v1 database; drafting then opens the resolved project for writing.
/// </summary>
public sealed class ProjectWorkspaceResolver
{
    private readonly SqliteProjectStore _store;

    public ProjectWorkspaceResolver(SqliteProjectStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public async Task<ProjectWorkspace> ResolveAsync(
        string projectId,
        string? episodeId,
        bool forWriting,
        CancellationToken cancellationToken = default)
    {
        var stored = await _store
            .OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        Episode? episode = null;
        var normalizedEpisodeId = episodeId?.Trim();
        if (!string.IsNullOrEmpty(normalizedEpisodeId))
        {
            // A project-level command only needs project identity, so reading a
            // v1 database without an episode must not require hierarchy tables.
            var hierarchy = await _store
                .LoadHierarchyAsync(stored.Project.Id, cancellationToken)
                .ConfigureAwait(false);
            episode = hierarchy.Episodes.FirstOrDefault(
                item => string.Equals(item.Id, normalizedEpisodeId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Episode '{normalizedEpisodeId}' does not exist in project "
                    + $"'{stored.Project.Id}'.");
        }

        if (forWriting)
        {
            stored = await _store
                .OpenAsync(stored.Project.Id, cancellationToken)
                .ConfigureAwait(false);
        }

        return new ProjectWorkspace(stored, episode);
    }
}
