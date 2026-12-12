using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Projects;

/// <summary>A series within a project. Series are optional.</summary>
public sealed record Series
{
    /// <summary>Longest accepted series title.</summary>
    public const int TitleMaxLength = 200;

    private Series(string id, string title, DateTimeOffset createdAt, int position)
    {
        Id = id;
        Title = title;
        CreatedAt = createdAt;
        Position = position;
    }

    /// <summary>Stable, project-local series identifier.</summary>
    public string Id { get; }

    /// <summary>Human-readable series title, trimmed.</summary>
    public string Title { get; }

    /// <summary>When the series was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>1-based position within the project's series. Zero is unassigned.</summary>
    public int Position { get; }

    /// <summary>Creates a series, or throws when a field is unusable.</summary>
    public static Series Create(
        string id,
        string title,
        DateTimeOffset createdAt,
        int position = 0) =>
        new(
            SlugId.Validate(id, nameof(id), "Series id"),
            TextValue.Required(title, nameof(title), "Series title", TitleMaxLength),
            createdAt,
            ValidatePosition(position));

    /// <summary>Returns a copy at a new sibling position.</summary>
    public Series WithPosition(int position) =>
        Create(Id, Title, CreatedAt, position);

    private static int ValidatePosition(int position) =>
        position >= 0
            ? position
            : throw new ArgumentOutOfRangeException(
                nameof(position), position, "Position cannot be negative.");
}
