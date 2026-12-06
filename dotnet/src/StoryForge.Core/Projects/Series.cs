using StoryForge.Core.Common;

namespace StoryForge.Core.Projects;

/// <summary>A series within a project. Series are optional.</summary>
public sealed record Series
{
    /// <summary>Longest accepted series title.</summary>
    public const int TitleMaxLength = 200;

    private Series(string id, string title, DateTimeOffset createdAt)
    {
        Id = id;
        Title = title;
        CreatedAt = createdAt;
    }

    /// <summary>Stable, project-local series identifier.</summary>
    public string Id { get; }

    /// <summary>Human-readable series title, trimmed.</summary>
    public string Title { get; }

    /// <summary>When the series was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates a series, or throws when a field is unusable.</summary>
    public static Series Create(string id, string title, DateTimeOffset createdAt) =>
        new(
            SlugId.Validate(id, nameof(id), "Series id"),
            TextValue.Required(title, nameof(title), "Series title", TitleMaxLength),
            createdAt);
}
