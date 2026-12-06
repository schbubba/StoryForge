using StoryForge.Core.Common;

namespace StoryForge.Core.Projects;

/// <summary>A season within a series. Seasons are optional.</summary>
public sealed record Season
{
    /// <summary>Longest accepted season title.</summary>
    public const int TitleMaxLength = 200;

    private Season(
        string id,
        string seriesId,
        string title,
        DateTimeOffset createdAt)
    {
        Id = id;
        SeriesId = seriesId;
        Title = title;
        CreatedAt = createdAt;
    }

    /// <summary>Stable, project-local season identifier.</summary>
    public string Id { get; }

    /// <summary>The series that owns this season.</summary>
    public string SeriesId { get; }

    /// <summary>Human-readable season title, trimmed.</summary>
    public string Title { get; }

    /// <summary>When the season was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates a season, or throws when a field is unusable.</summary>
    public static Season Create(
        string id,
        string seriesId,
        string title,
        DateTimeOffset createdAt) =>
        new(
            SlugId.Validate(id, nameof(id), "Season id"),
            SlugId.Validate(seriesId, nameof(seriesId), "Series id"),
            TextValue.Required(title, nameof(title), "Season title", TitleMaxLength),
            createdAt);
}
