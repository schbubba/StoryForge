namespace StoryForge.ShortDrama.Projects;

/// <summary>
/// A project and its optional hierarchy. The lists are copied and validated
/// against each other so a hierarchy cannot be saved with missing or
/// mismatched parents. Positions are normalized per sibling scope so they
/// start at 1 and remain contiguous.
/// </summary>
public sealed class ProjectHierarchy
{
    public ProjectHierarchy(
        Project project,
        IEnumerable<Series> series,
        IEnumerable<Season> seasons,
        IEnumerable<Episode> episodes)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(seasons);
        ArgumentNullException.ThrowIfNull(episodes);

        var seriesList = series.ToArray();
        var seasonList = seasons.ToArray();
        var episodeList = episodes.ToArray();

        var seriesIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in seriesList)
        {
            if (!seriesIds.Add(item.Id))
            {
                throw new ArgumentException(
                    $"Series id '{item.Id}' appears more than once.",
                    nameof(series));
            }
        }

        var seasonSeries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in seasonList)
        {
            if (!seriesIds.Contains(item.SeriesId))
            {
                throw new ArgumentException(
                    $"Season '{item.Id}' references missing series '{item.SeriesId}'.",
                    nameof(seasons));
            }

            if (seasonSeries.ContainsKey(item.Id))
            {
                throw new ArgumentException(
                    $"Season id '{item.Id}' appears more than once.",
                    nameof(seasons));
            }

            seasonSeries[item.Id] = item.SeriesId;
        }

        var episodeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in episodeList)
        {
            if (!episodeIds.Add(item.Id))
            {
                throw new ArgumentException(
                    $"Episode id '{item.Id}' appears more than once.",
                    nameof(episodes));
            }

            if (item.SeriesId is not null && !seriesIds.Contains(item.SeriesId))
            {
                throw new ArgumentException(
                    $"Episode '{item.Id}' references missing series '{item.SeriesId}'.",
                    nameof(episodes));
            }

            if (item.SeasonId is null)
            {
                continue;
            }

            if (!seasonSeries.TryGetValue(item.SeasonId, out var seasonSeriesId))
            {
                throw new ArgumentException(
                    $"Episode '{item.Id}' references missing season '{item.SeasonId}'.",
                    nameof(episodes));
            }

            if (!string.Equals(seasonSeriesId, item.SeriesId, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Episode '{item.Id}' season '{item.SeasonId}' does not belong to "
                    + $"series '{item.SeriesId}'.",
                    nameof(episodes));
            }
        }

        Project = project;
        Series = NormalizeScope(
            seriesList,
            item => item.Position,
            item => item.CreatedAt,
            item => item.Id,
            (item, position) => item.WithPosition(position),
            nameof(series));
        Seasons = NormalizeScopes(
            seasonList,
            item => item.SeriesId,
            item => item.Position,
            item => item.CreatedAt,
            item => item.Id,
            (item, position) => item.WithPosition(position),
            nameof(seasons));
        Episodes = NormalizeScopes(
            episodeList,
            item => (item.SeasonId, item.SeriesId),
            item => item.Position,
            item => item.CreatedAt,
            item => item.Id,
            (item, position) => item.WithPosition(position),
            nameof(episodes));
    }

    public Project Project { get; }

    public IReadOnlyList<Series> Series { get; }

    public IReadOnlyList<Season> Seasons { get; }

    public IReadOnlyList<Episode> Episodes { get; }

    private static IReadOnlyList<T> NormalizeScopes<T, TKey>(
        IEnumerable<T> items,
        Func<T, TKey> scope,
        Func<T, int> position,
        Func<T, DateTimeOffset> createdAt,
        Func<T, string> id,
        Func<T, int, T> withPosition,
        string parameter)
        where TKey : notnull
    {
        var normalized = new List<T>();
        foreach (var group in items.GroupBy(scope))
        {
            normalized.AddRange(
                NormalizeScope(group, position, createdAt, id, withPosition, parameter));
        }

        return normalized;
    }

    private static IReadOnlyList<T> NormalizeScope<T>(
        IEnumerable<T> items,
        Func<T, int> position,
        Func<T, DateTimeOffset> createdAt,
        Func<T, string> id,
        Func<T, int, T> withPosition,
        string parameter)
    {
        var list = items.ToArray();
        if (list.Length == 0)
        {
            return list;
        }

        var assigned = list.Count(item => position(item) > 0);
        if (assigned == 0)
        {
            return list
                .OrderBy(createdAt)
                .ThenBy(id, StringComparer.Ordinal)
                .Select((item, index) => withPosition(item, index + 1))
                .ToArray();
        }

        if (assigned != list.Length)
        {
            throw new ArgumentException(
                "Positions must be assigned for every sibling or for none.",
                parameter);
        }

        var positions = list
            .Select(position)
            .OrderBy(value => value)
            .ToArray();
        for (var index = 0; index < positions.Length; index++)
        {
            if (positions[index] != index + 1)
            {
                throw new ArgumentException(
                    "Sibling positions must be 1-based and contiguous.",
                    parameter);
            }
        }

        return list
            .OrderBy(position)
            .ThenBy(id, StringComparer.Ordinal)
            .ToArray();
    }
}
