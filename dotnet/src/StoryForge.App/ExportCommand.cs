using StoryForge.App.Exports;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Exports;
using StoryForge.ShortDrama.Projects;

namespace StoryForge.App;

/// <summary>One file written by an export.</summary>
public sealed record ExportedFile(string Path, ExportedDocument Document);

/// <summary>
/// Exports approved episode and season artifacts without calling a model. The
/// graph decides which exact version is approved; the stored record supplies its
/// text; a project-local JSON file supplies credits and custom profiles.
/// </summary>
public sealed class ExportCommand
{
    private readonly SqliteProjectStore _store;
    private readonly TimeProvider _clock;
    private readonly ProjectExportSettingsStore _settings;

    public ExportCommand(
        SqliteProjectStore store,
        TimeProvider clock,
        ProjectExportSettingsStore? settings = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        _store = store;
        _clock = clock;
        _settings = settings ?? new ProjectExportSettingsStore();
    }

    /// <summary>Reads the project's export settings.</summary>
    public Task<ProjectExportSettings> ReadSettingsAsync(
        string projectId,
        CancellationToken cancellationToken = default) =>
        ReadSettingsForProjectAsync(projectId, cancellationToken);

    /// <summary>Replaces the project's credits.</summary>
    public async Task SaveCreditsAsync(
        string projectId,
        ProjectCredits credits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credits);
        var stored = await _store.OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var current = await _settings.LoadAsync(stored.Directory, cancellationToken)
            .ConfigureAwait(false);
        await _settings.SaveAsync(
                stored.Directory,
                current with { Credits = credits },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Adds or replaces one custom export profile. Built-in profile names are
    /// rejected so a project cannot silently change the meaning of <c>markdown</c>.
    /// </summary>
    public async Task SaveProfileAsync(
        string projectId,
        ExportProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        if (string.Equals(profile.Name, ExportProfileCatalog.MarkdownName, StringComparison.Ordinal)
            || string.Equals(profile.Name, ExportProfileCatalog.FountainName, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Export profile '{profile.Name}' is built in and cannot be redefined.",
                nameof(profile));
        }

        var stored = await _store.OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var current = await _settings.LoadAsync(stored.Directory, cancellationToken)
            .ConfigureAwait(false);
        var profiles = current.Profiles
            .Where(item => !string.Equals(item.Name, profile.Name, StringComparison.Ordinal))
            .Append(profile)
            .OrderBy(item => item.Name, StringComparer.Ordinal)
            .ToArray();
        await _settings.SaveAsync(
                stored.Directory,
                current with { Profiles = profiles },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Exports one approved episode draft to a file.</summary>
    /// <exception cref="InvalidDataException">
    /// The episode or its approved version does not exist.
    /// </exception>
    public async Task<ExportedFile> ExportEpisodeAsync(
        string projectId,
        string episodeId,
        string? profileName,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(episodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var context = await LoadContextAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var episode = context.Hierarchy.Episodes.FirstOrDefault(
            item => string.Equals(item.Id, episodeId, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Episode '{episodeId}' does not exist in project '{projectId}'.");
        var node = ExportSelection.RequireApprovedEpisodeDraft(context.Graph, episodeId);
        var profile = ExportProfileCatalog.Resolve(profileName, context.Settings.Profiles);
        var body = await ReadContentAsync(context.Project.Directory, node, cancellationToken)
            .ConfigureAwait(false);
        var metadata = CreateMetadata(context, episode, node, profile);
        var text = ExportRenderer.RenderEpisode(metadata, body);
        await WriteFileAsync(outputPath, text, cancellationToken).ConfigureAwait(false);
        return new ExportedFile(
            Path.GetFullPath(outputPath),
            new ExportedDocument(text, profile.Format, EpisodeCount: 1));
    }

    /// <summary>
    /// Exports every episode in a season, in hierarchy order. The export is
    /// refused if any season episode lacks an approved draft.
    /// </summary>
    public async Task<ExportedFile> ExportSeasonAsync(
        string projectId,
        string seasonId,
        string? profileName,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(seasonId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var context = await LoadContextAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var season = context.Hierarchy.Seasons.FirstOrDefault(
            item => string.Equals(item.Id, seasonId, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Season '{seasonId}' does not exist in project '{projectId}'.");
        var episodes = context.Hierarchy.Episodes
            .Where(item => string.Equals(item.SeasonId, seasonId, StringComparison.Ordinal))
            .OrderBy(item => item.Position == 0 ? int.MaxValue : item.Position)
            .ThenBy(item => item.CreatedAt)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        if (episodes.Length == 0)
        {
            throw new InvalidDataException(
                $"Season '{seasonId}' has no episodes to export.");
        }

        var missing = new List<string>();
        var selected = new List<(Episode Episode, ArtifactNode Node)>(episodes.Length);
        foreach (var episode in episodes)
        {
            try
            {
                selected.Add((
                    episode,
                    ExportSelection.RequireApprovedEpisodeDraft(context.Graph, episode.Id)));
            }
            catch (InvalidDataException)
            {
                missing.Add(episode.Id);
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidDataException(
                $"Season '{seasonId}' cannot be exported because these episodes have "
                + $"no approved episode draft: {string.Join(", ", missing)}.");
        }

        var profile = ExportProfileCatalog.Resolve(profileName, context.Settings.Profiles);
        var documents = new List<(EpisodeExportMetadata Metadata, string Body)>(episodes.Length);
        foreach (var (episode, node) in selected)
        {
            var body = await ReadContentAsync(
                    context.Project.Directory, node, cancellationToken)
                .ConfigureAwait(false);
            documents.Add((CreateMetadata(context, episode, node, profile), body));
        }

        var now = _clock.GetUtcNow();
        var text = ExportRenderer.RenderSeason(
            context.Project.Project.Id,
            context.Project.Project.Title,
            season.Id,
            season.Title,
            documents,
            profile,
            context.Settings.Credits,
            now);
        await WriteFileAsync(outputPath, text, cancellationToken).ConfigureAwait(false);
        return new ExportedFile(
            Path.GetFullPath(outputPath),
            new ExportedDocument(text, profile.Format, EpisodeCount: episodes.Length));
    }

    private async Task<ProjectExportSettings> ReadSettingsForProjectAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        var stored = await _store.OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        return await _settings.LoadAsync(stored.Directory, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ExportContext> LoadContextAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var project = await _store.OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var hierarchy = await _store.LoadHierarchyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var graph = (await _store.LoadArtifactGraphAsync(projectId, cancellationToken)
                .ConfigureAwait(false))
            .Graph;
        var settings = await _settings.LoadAsync(project.Directory, cancellationToken)
            .ConfigureAwait(false);
        return new ExportContext(project, hierarchy, graph, settings);
    }

    private async Task<string> ReadContentAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken)
    {
        var reader = new ProjectArtifactContentReader(new RevisionStore(), _clock);
        var content = await reader
            .ReadAsync(projectDirectory, node, cancellationToken)
            .ConfigureAwait(false);
        return content.Text;
    }

    private EpisodeExportMetadata CreateMetadata(
        ExportContext context,
        Episode episode,
        ArtifactNode node,
        ExportProfile profile)
    {
        var season = episode.SeasonId is string seasonId
            ? context.Hierarchy.Seasons.FirstOrDefault(
                item => string.Equals(item.Id, seasonId, StringComparison.Ordinal))
            : null;
        return new EpisodeExportMetadata
        {
            ProjectId = context.Project.Project.Id,
            ProjectTitle = context.Project.Project.Title,
            EpisodeId = episode.Id,
            EpisodeTitle = episode.Title,
            SeasonId = season?.Id,
            SeasonTitle = season?.Title,
            EpisodePosition = episode.Position == 0 ? null : episode.Position,
            Artifact = node.Ref,
            ContentHash = node.ContentHash,
            Credits = context.Settings.Credits,
            Profile = profile,
            ExportedAt = _clock.GetUtcNow(),
        };
    }

    private static async Task WriteFileAsync(
        string outputPath,
        string text,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, text, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, fullPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }

    private sealed record ExportContext(
        StoredProject Project,
        ProjectHierarchy Hierarchy,
        ArtifactGraph Graph,
        ProjectExportSettings Settings);
}
