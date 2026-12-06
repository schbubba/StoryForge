using StoryForge.Core.Projects;

namespace StoryForge.App.Storage.Projects;

/// <summary>A resolved project and the draft directory that belongs to it.</summary>
public sealed record ProjectWorkspace(
    StoredProject Project,
    ProjectHierarchy Hierarchy,
    Episode? Episode)
{
    /// <summary>Project-scoped draft records live beside the project database.</summary>
    public string DraftsDirectory => Path.Combine(Project.Directory, "drafts");
}

/// <summary>
/// Resolves a project id and optional episode id before a command runs.
/// Validation reads are read-only; drafting opens the project for writing so a
/// v1 database can be migrated before its hierarchy is used.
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
        var stored = forWriting
            ? await _store.OpenAsync(projectId, cancellationToken).ConfigureAwait(false)
            : await _store.OpenReadOnlyAsync(projectId, cancellationToken).ConfigureAwait(false);
        var hierarchy = await _store
            .LoadHierarchyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        Episode? episode = null;
        var normalizedEpisodeId = episodeId?.Trim();
        if (!string.IsNullOrEmpty(normalizedEpisodeId))
        {
            episode = hierarchy.Episodes.FirstOrDefault(
                item => string.Equals(item.Id, normalizedEpisodeId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Episode '{normalizedEpisodeId}' does not exist in project "
                    + $"'{stored.Project.Id}'.");
        }

        return new ProjectWorkspace(stored, hierarchy, episode);
    }
}
