namespace StoryForge.Core.Projects;

/// <summary>
/// A project and its optional hierarchy. The lists are copied and validated
/// against each other so a hierarchy cannot be saved with missing or
/// mismatched parents.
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
        Series = seriesList;
        Seasons = seasonList;
        Episodes = episodeList;
    }

    public Project Project { get; }

    public IReadOnlyList<Series> Series { get; }

    public IReadOnlyList<Season> Seasons { get; }

    public IReadOnlyList<Episode> Episodes { get; }
}
