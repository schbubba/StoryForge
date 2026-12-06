using StoryForge.App.Storage.Projects;
using StoryForge.Core.Projects;

namespace StoryForge.App;

/// <summary>
/// Creates series, seasons and episodes in a schema-v2 project and prints the
/// hierarchy in its group order: project episodes, series, series-direct
/// episodes, seasons and season episodes. It does not add positions, numbering
/// or user-defined ordering; those are schema v3.
/// </summary>
public sealed class ProjectHierarchyCommand
{
    private readonly SqliteProjectStore _store;
    private readonly TimeProvider _clock;

    public ProjectHierarchyCommand(SqliteProjectStore store, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);

        _store = store;
        _clock = clock;
    }

    public async Task<int> CreateSeriesAsync(
        string projectId,
        string seriesId,
        string title,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var hierarchy = await _store
            .LoadHierarchyForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        EnsureUniqueSeries(hierarchy, seriesId);

        var series = Series.Create(seriesId, title, _clock.GetUtcNow());
        var updated = new ProjectHierarchy(
            hierarchy.Project,
            hierarchy.Series.Append(series),
            hierarchy.Seasons,
            hierarchy.Episodes);
        await _store.SaveHierarchyAsync(projectId, updated, cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"project: {hierarchy.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"series: {series.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {series.Title}").ConfigureAwait(false);
        return 0;
    }

    public async Task<int> CreateSeasonAsync(
        string projectId,
        string seriesId,
        string seasonId,
        string title,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var hierarchy = await _store
            .LoadHierarchyForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var series = hierarchy.Series.FirstOrDefault(
            item => string.Equals(item.Id, seriesId, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Series '{seriesId}' does not exist in project '{hierarchy.Project.Id}'.");
        EnsureUniqueSeason(hierarchy, seasonId);

        var season = Season.Create(seasonId, series.Id, title, _clock.GetUtcNow());
        var updated = new ProjectHierarchy(
            hierarchy.Project,
            hierarchy.Series,
            hierarchy.Seasons.Append(season),
            hierarchy.Episodes);
        await _store.SaveHierarchyAsync(projectId, updated, cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"project: {hierarchy.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"series: {series.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"season: {season.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {season.Title}").ConfigureAwait(false);
        return 0;
    }

    public async Task<int> CreateEpisodeAsync(
        string projectId,
        string episodeId,
        string title,
        string? seriesId,
        string? seasonId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (seasonId is not null && seriesId is null)
        {
            throw new InvalidDataException("An episode with a season must also have a series.");
        }

        var hierarchy = await _store
            .LoadHierarchyForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        Series? series = null;
        if (seriesId is not null)
        {
            series = hierarchy.Series.FirstOrDefault(
                item => string.Equals(item.Id, seriesId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Series '{seriesId}' does not exist in project '{hierarchy.Project.Id}'.");
        }

        Season? season = null;
        if (seasonId is not null)
        {
            season = hierarchy.Seasons.FirstOrDefault(
                item => string.Equals(item.Id, seasonId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Season '{seasonId}' does not exist in project '{hierarchy.Project.Id}'.");

            if (!string.Equals(season.SeriesId, series!.Id, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Season '{season.Id}' belongs to series '{season.SeriesId}', "
                    + $"not series '{series.Id}'.");
            }
        }

        EnsureUniqueEpisode(hierarchy, episodeId);

        var episode = Episode.Create(
            episodeId,
            title,
            series?.Id,
            season?.Id,
            _clock.GetUtcNow());
        var updated = new ProjectHierarchy(
            hierarchy.Project,
            hierarchy.Series,
            hierarchy.Seasons,
            hierarchy.Episodes.Append(episode));
        await _store.SaveHierarchyAsync(projectId, updated, cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"project: {hierarchy.Project.Id}").ConfigureAwait(false);
        if (series is not null)
        {
            await output.WriteLineAsync($"series: {series.Id}").ConfigureAwait(false);
        }

        if (season is not null)
        {
            await output.WriteLineAsync($"season: {season.Id}").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"episode: {episode.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {episode.Title}").ConfigureAwait(false);
        return 0;
    }

    public async Task<int> TreeAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var hierarchy = await _store
            .LoadHierarchyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var series = Order(
            hierarchy.Series,
            item => item.CreatedAt,
            item => item.Id).ToArray();

        await output.WriteLineAsync($"project: {hierarchy.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {hierarchy.Project.Title}").ConfigureAwait(false);

        foreach (var episode in Order(
            hierarchy.Episodes.Where(
                candidate => candidate.SeriesId is null && candidate.SeasonId is null),
            candidate => candidate.CreatedAt,
            candidate => candidate.Id))
        {
            await output.WriteLineAsync(
                    $"episode: {episode.Id}\t{episode.Title}")
                .ConfigureAwait(false);
        }

        foreach (var item in series)
        {
            await output.WriteLineAsync($"series: {item.Id}\t{item.Title}").ConfigureAwait(false);

            foreach (var episode in Order(
                hierarchy.Episodes.Where(
                    candidate => string.Equals(
                            candidate.SeriesId, item.Id, StringComparison.Ordinal)
                        && candidate.SeasonId is null),
                candidate => candidate.CreatedAt,
                candidate => candidate.Id))
            {
                await output.WriteLineAsync(
                        $"  episode: {episode.Id}\t{episode.Title}")
                    .ConfigureAwait(false);
            }

            foreach (var season in Order(
                hierarchy.Seasons.Where(
                    candidate => string.Equals(
                        candidate.SeriesId, item.Id, StringComparison.Ordinal)),
                candidate => candidate.CreatedAt,
                candidate => candidate.Id))
            {
                await output.WriteLineAsync(
                        $"  season: {season.Id}\t{season.Title}")
                    .ConfigureAwait(false);

                foreach (var episode in Order(
                    hierarchy.Episodes.Where(
                        candidate => string.Equals(
                            candidate.SeasonId, season.Id, StringComparison.Ordinal)),
                    candidate => candidate.CreatedAt,
                    candidate => candidate.Id))
                {
                    await output.WriteLineAsync(
                            $"    episode: {episode.Id}\t{episode.Title}")
                        .ConfigureAwait(false);
                }
            }
        }

        return 0;
    }

    private static void EnsureUniqueSeries(ProjectHierarchy hierarchy, string id)
    {
        if (hierarchy.Series.Any(
            item => string.Equals(item.Id, id, StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                $"Series '{id}' already exists in project '{hierarchy.Project.Id}'.");
        }
    }

    private static void EnsureUniqueSeason(ProjectHierarchy hierarchy, string id)
    {
        if (hierarchy.Seasons.Any(
            item => string.Equals(item.Id, id, StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                $"Season '{id}' already exists in project '{hierarchy.Project.Id}'.");
        }
    }

    private static void EnsureUniqueEpisode(ProjectHierarchy hierarchy, string id)
    {
        if (hierarchy.Episodes.Any(
            item => string.Equals(item.Id, id, StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                $"Episode '{id}' already exists in project '{hierarchy.Project.Id}'.");
        }
    }

    private static IEnumerable<T> Order<T>(
        IEnumerable<T> items,
        Func<T, DateTimeOffset> createdAt,
        Func<T, string> id) =>
        items.OrderBy(createdAt).ThenBy(id, StringComparer.Ordinal);
}
