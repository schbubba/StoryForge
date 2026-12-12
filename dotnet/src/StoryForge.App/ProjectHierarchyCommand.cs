using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Projects;

namespace StoryForge.App;

/// <summary>
/// Creates and moves series, seasons and episodes in a schema-v3 project and
/// prints the hierarchy in position order. Display numbers are derived from the
/// stored sibling positions.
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

        var series = Series.Create(
            seriesId,
            title,
            _clock.GetUtcNow(),
            NextPosition(hierarchy.Series.Select(item => item.Position)));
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
        var series = FindSeries(hierarchy, seriesId);
        EnsureUniqueSeason(hierarchy, seasonId);

        var season = Season.Create(
            seasonId,
            series.Id,
            title,
            _clock.GetUtcNow(),
            NextPosition(
                hierarchy.Seasons
                    .Where(item => string.Equals(
                        item.SeriesId, series.Id, StringComparison.Ordinal))
                    .Select(item => item.Position)));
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
            series = FindSeries(hierarchy, seriesId);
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
            _clock.GetUtcNow(),
            NextPosition(
                hierarchy.Episodes
                    .Where(item => SameScope(item, series?.Id, season?.Id))
                    .Select(item => item.Position)));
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

    public async Task<int> MoveSeriesAsync(
        string projectId,
        string seriesId,
        string? beforeId,
        string? afterId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var hierarchy = await _store
            .LoadHierarchyForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var target = FindSeries(hierarchy, seriesId);
        var series = MoveInScope(
            hierarchy.Series,
            target.Id,
            beforeId,
            afterId,
            item => item.Id,
            item => item.Position,
            (item, position) => item.WithPosition(position),
            "Series");
        var updated = new ProjectHierarchy(
            hierarchy.Project,
            series,
            hierarchy.Seasons,
            hierarchy.Episodes);
        await _store.SaveHierarchyAsync(projectId, updated, cancellationToken).ConfigureAwait(false);

        var moved = series.First(item => string.Equals(
            item.Id, target.Id, StringComparison.Ordinal));
        await WriteMovedAsync(
            output, hierarchy.Project.Id, "series", moved.Id, moved.Position, null, null);
        return 0;
    }

    public async Task<int> MoveSeasonAsync(
        string projectId,
        string seriesId,
        string seasonId,
        string? beforeId,
        string? afterId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var hierarchy = await _store
            .LoadHierarchyForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var series = FindSeries(hierarchy, seriesId);
        var target = hierarchy.Seasons.FirstOrDefault(
            item => string.Equals(item.Id, seasonId, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Season '{seasonId}' does not exist in project '{hierarchy.Project.Id}'.");
        if (!string.Equals(target.SeriesId, series.Id, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Season '{target.Id}' belongs to series '{target.SeriesId}', "
                + $"not series '{series.Id}'.");
        }

        var seasons = MoveInScope(
            hierarchy.Seasons
                .Where(item => string.Equals(
                    item.SeriesId, series.Id, StringComparison.Ordinal))
                .ToArray(),
            target.Id,
            beforeId,
            afterId,
            item => item.Id,
            item => item.Position,
            (item, position) => item.WithPosition(position),
            "Season");
        seasons = MergeScope(
            hierarchy.Seasons,
            seasons,
            item => item.Id);
        var updated = new ProjectHierarchy(
            hierarchy.Project,
            hierarchy.Series,
            seasons,
            hierarchy.Episodes);
        await _store.SaveHierarchyAsync(projectId, updated, cancellationToken).ConfigureAwait(false);

        var moved = seasons.First(item => string.Equals(
            item.Id, target.Id, StringComparison.Ordinal));
        await WriteMovedAsync(
            output, hierarchy.Project.Id, "season", moved.Id, moved.Position, series.Id, null);
        return 0;
    }

    public async Task<int> MoveEpisodeAsync(
        string projectId,
        string episodeId,
        string? beforeId,
        string? afterId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var hierarchy = await _store
            .LoadHierarchyForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var target = hierarchy.Episodes.FirstOrDefault(
            item => string.Equals(item.Id, episodeId, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Episode '{episodeId}' does not exist in project '{hierarchy.Project.Id}'.");

        var episodes = MoveInScope(
            hierarchy.Episodes
                .Where(item => SameScope(item, target.SeriesId, target.SeasonId))
                .ToArray(),
            target.Id,
            beforeId,
            afterId,
            item => item.Id,
            item => item.Position,
            (item, position) => item.WithPosition(position),
            "Episode");
        episodes = MergeScope(
            hierarchy.Episodes,
            episodes,
            item => item.Id);
        var updated = new ProjectHierarchy(
            hierarchy.Project,
            hierarchy.Series,
            hierarchy.Seasons,
            episodes);
        await _store.SaveHierarchyAsync(projectId, updated, cancellationToken).ConfigureAwait(false);

        var moved = episodes.First(item => string.Equals(
            item.Id, target.Id, StringComparison.Ordinal));
        await WriteMovedAsync(
            output,
            hierarchy.Project.Id,
            "episode",
            moved.Id,
            moved.Position,
            moved.SeriesId,
            moved.SeasonId);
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
            item => item.Position,
            item => item.Id).ToArray();

        await output.WriteLineAsync($"project: {hierarchy.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"title: {hierarchy.Project.Title}").ConfigureAwait(false);

        foreach (var episode in Order(
            hierarchy.Episodes.Where(
                candidate => candidate.SeriesId is null && candidate.SeasonId is null),
            candidate => candidate.Position,
            candidate => candidate.Id))
        {
            await WriteTreeNodeAsync(output, "episode", episode.Id, episode.Title, episode.Position)
                .ConfigureAwait(false);
        }

        foreach (var item in series)
        {
            await WriteTreeNodeAsync(output, "series", item.Id, item.Title, item.Position)
                .ConfigureAwait(false);

            foreach (var episode in Order(
                hierarchy.Episodes.Where(
                    candidate => string.Equals(
                            candidate.SeriesId, item.Id, StringComparison.Ordinal)
                        && candidate.SeasonId is null),
                candidate => candidate.Position,
                candidate => candidate.Id))
            {
                await WriteTreeNodeAsync(
                        output, "episode", episode.Id, episode.Title, episode.Position, "  ")
                    .ConfigureAwait(false);
            }

            foreach (var season in Order(
                hierarchy.Seasons.Where(
                    candidate => string.Equals(
                        candidate.SeriesId, item.Id, StringComparison.Ordinal)),
                candidate => candidate.Position,
                candidate => candidate.Id))
            {
                await WriteTreeNodeAsync(
                        output, "season", season.Id, season.Title, season.Position, "  ")
                    .ConfigureAwait(false);

                foreach (var episode in Order(
                    hierarchy.Episodes.Where(
                        candidate => string.Equals(
                            candidate.SeasonId, season.Id, StringComparison.Ordinal)),
                    candidate => candidate.Position,
                    candidate => candidate.Id))
                {
                    await WriteTreeNodeAsync(
                            output, "episode", episode.Id, episode.Title, episode.Position, "    ")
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

    private static Series FindSeries(ProjectHierarchy hierarchy, string seriesId) =>
        hierarchy.Series.FirstOrDefault(
            item => string.Equals(item.Id, seriesId, StringComparison.Ordinal))
        ?? throw new InvalidDataException(
            $"Series '{seriesId}' does not exist in project '{hierarchy.Project.Id}'.");

    private static bool SameScope(Episode episode, string? seriesId, string? seasonId) =>
        string.Equals(episode.SeriesId, seriesId, StringComparison.Ordinal)
        && string.Equals(episode.SeasonId, seasonId, StringComparison.Ordinal);

    private static int NextPosition(IEnumerable<int> positions)
    {
        var position = positions.Where(value => value > 0).DefaultIfEmpty(0).Max();
        return position + 1;
    }

    private static IReadOnlyList<T> MoveInScope<T>(
        IReadOnlyList<T> siblings,
        string targetId,
        string? beforeId,
        string? afterId,
        Func<T, string> id,
        Func<T, int> position,
        Func<T, int, T> withPosition,
        string kind)
    {
        if ((beforeId is null) == (afterId is null))
        {
            throw new InvalidDataException(
                $"Exactly one of '--before' or '--after' is required for {kind.ToLowerInvariant()} moves.");
        }

        var anchorId = beforeId ?? afterId!;
        if (string.Equals(targetId, anchorId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{kind} '{targetId}' cannot be moved relative to itself.");
        }

        var target = siblings.FirstOrDefault(
            item => string.Equals(id(item), targetId, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"Cannot move missing {kind.ToLowerInvariant()} '{targetId}'.");
        var anchor = siblings.FirstOrDefault(
            item => string.Equals(id(item), anchorId, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"{kind} '{anchorId}' is not a sibling of '{targetId}'.");

        var ordered = siblings
            .OrderBy(position)
            .ThenBy(id, StringComparer.Ordinal)
            .ToList();
        ordered.Remove(target);
        var anchorIndex = ordered.FindIndex(
            item => string.Equals(id(item), anchorId, StringComparison.Ordinal));
        ordered.Insert(afterId is null ? anchorIndex : anchorIndex + 1, target);

        return ordered
            .Select((item, index) => withPosition(item, index + 1))
            .ToArray();
    }

    private static IReadOnlyList<T> MergeScope<T>(
        IReadOnlyList<T> all,
        IReadOnlyList<T> moved,
        Func<T, string> id)
    {
        var byId = moved.ToDictionary(id, StringComparer.Ordinal);
        return all
            .Select(item => byId.TryGetValue(id(item), out var updated) ? updated : item)
            .ToArray();
    }

    private static IEnumerable<T> Order<T>(
        IEnumerable<T> items,
        Func<T, int> position,
        Func<T, string> id) =>
        items.OrderBy(position).ThenBy(id, StringComparer.Ordinal);

    private static Task WriteTreeNodeAsync(
        TextWriter output,
        string kind,
        string id,
        string title,
        int position,
        string indent = "") =>
        output.WriteLineAsync($"{indent}{kind}: {id}\t{title}\t#{position}");

    private static async Task WriteMovedAsync(
        TextWriter output,
        string projectId,
        string kind,
        string id,
        int position,
        string? seriesId,
        string? seasonId)
    {
        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        if (seriesId is not null)
        {
            await output.WriteLineAsync($"series: {seriesId}").ConfigureAwait(false);
        }

        if (seasonId is not null)
        {
            await output.WriteLineAsync($"season: {seasonId}").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"{kind}: {id}").ConfigureAwait(false);
        await output.WriteLineAsync($"position: {position}").ConfigureAwait(false);
    }
}
