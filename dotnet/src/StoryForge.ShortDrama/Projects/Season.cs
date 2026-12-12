using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Projects;

/// <summary>A season within a series. Seasons are optional.</summary>
public sealed record Season
{
    /// <summary>Longest accepted season title.</summary>
    public const int TitleMaxLength = 200;

    private Season(
        string id,
        string seriesId,
        string title,
        DateTimeOffset createdAt,
        int position)
    {
        Id = id;
        SeriesId = seriesId;
        Title = title;
        CreatedAt = createdAt;
        Position = position;
    }

    /// <summary>Stable, project-local season identifier.</summary>
    public string Id { get; }

    /// <summary>The series that owns this season.</summary>
    public string SeriesId { get; }

    /// <summary>Human-readable season title, trimmed.</summary>
    public string Title { get; }

    /// <summary>When the season was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>1-based position within the owning series. Zero is unassigned.</summary>
    public int Position { get; }

    /// <summary>Creates a season, or throws when a field is unusable.</summary>
    public static Season Create(
        string id,
        string seriesId,
        string title,
        DateTimeOffset createdAt,
        int position = 0) =>
        new(
            SlugId.Validate(id, nameof(id), "Season id"),
            SlugId.Validate(seriesId, nameof(seriesId), "Series id"),
            TextValue.Required(title, nameof(title), "Season title", TitleMaxLength),
            createdAt,
            ValidatePosition(position));

    /// <summary>Returns a copy at a new sibling position.</summary>
    public Season WithPosition(int position) =>
        Create(Id, SeriesId, Title, CreatedAt, position);

    private static int ValidatePosition(int position) =>
        position >= 0
            ? position
            : throw new ArgumentOutOfRangeException(
                nameof(position), position, "Position cannot be negative.");
}
