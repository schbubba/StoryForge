using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Projects;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// A resolved project, its optional episode, and its draft directory. Construct
/// it through <see cref="ProjectWorkspaceResolver"/> so its draft scope cannot
/// name a project or episode that was not read from the project database.
/// </summary>
public sealed record ProjectWorkspace
{
    internal ProjectWorkspace(StoredProject project, Episode? episode)
    {
        ArgumentNullException.ThrowIfNull(project);
        Project = project;
        Episode = episode;
    }

    public StoredProject Project { get; }

    public Episode? Episode { get; }

    /// <summary>Project-scoped draft records live beside the project database.</summary>
    public string DraftsDirectory => Path.Combine(Project.Directory, "drafts");

    /// <summary>
    /// Creates the validated scope a draft record can safely persist. The project
    /// and episode values come from the resolver, not from caller-supplied text.
    /// </summary>
    public DraftRecordScope DraftScope(
        string artifactType = DraftRecord.EpisodeDraftArtifactType,
        string? parentArtifactId = null,
        int? parentArtifactVersion = null) =>
        new(
            Project.Project.Id,
            Episode?.Id,
            artifactType,
            parentArtifactId,
            parentArtifactVersion);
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
