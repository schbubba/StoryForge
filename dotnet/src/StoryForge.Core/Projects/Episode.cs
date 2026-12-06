using StoryForge.Core.Common;

namespace StoryForge.Core.Projects;

/// <summary>
/// An episode within a project. Episodes may attach directly to the project,
/// to a series, or to a season inside a series.
/// </summary>
public sealed record Episode
{
    /// <summary>Longest accepted episode title.</summary>
    public const int TitleMaxLength = 200;

    private Episode(
        string id,
        string title,
        string? seriesId,
        string? seasonId,
        DateTimeOffset createdAt)
    {
        Id = id;
        Title = title;
        SeriesId = seriesId;
        SeasonId = seasonId;
        CreatedAt = createdAt;
    }

    /// <summary>Stable, project-local episode identifier.</summary>
    public string Id { get; }

    /// <summary>Human-readable episode title, trimmed.</summary>
    public string Title { get; }

    /// <summary>The optional series that owns this episode.</summary>
    public string? SeriesId { get; }

    /// <summary>The optional season that owns this episode.</summary>
    public string? SeasonId { get; }

    /// <summary>When the episode was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates an episode, or throws when a field is unusable.</summary>
    public static Episode Create(
        string id,
        string title,
        string? seriesId,
        string? seasonId,
        DateTimeOffset createdAt)
    {
        var normalizedSeriesId = SlugId.Optional(seriesId, nameof(seriesId), "Series id");
        var normalizedSeasonId = SlugId.Optional(seasonId, nameof(seasonId), "Season id");

        if (normalizedSeasonId is not null && normalizedSeriesId is null)
        {
            throw new ArgumentException(
                "An episode with a season must also have a series.",
                nameof(seasonId));
        }

        return new(
            SlugId.Validate(id, nameof(id), "Episode id"),
            TextValue.Required(title, nameof(title), "Episode title", TitleMaxLength),
            normalizedSeriesId,
            normalizedSeasonId,
            createdAt);
    }
}
