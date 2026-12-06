using System.Text.RegularExpressions;
using StoryForge.Core.Common;

namespace StoryForge.Core.Projects;

/// <summary>
/// A production project: the durable identity every later episode, story-bible
/// entry and artifact belongs to.
/// </summary>
public sealed record Project
{
    /// <summary>Longest accepted project id.</summary>
    public const int IdMaxLength = 64;

    /// <summary>Longest accepted project title.</summary>
    public const int TitleMaxLength = 200;

    private static readonly Regex IdPattern = new(
        "^[a-z0-9](?:[a-z0-9-]{0,62}[a-z0-9])?$",
        RegexOptions.CultureInvariant);

    private Project(string id, string title, DateTimeOffset createdAt)
    {
        Id = id;
        Title = title;
        CreatedAt = createdAt;
    }

    /// <summary>Stable, path-safe project identifier.</summary>
    public string Id { get; }

    /// <summary>Human-readable project title, trimmed.</summary>
    public string Title { get; }

    /// <summary>When the project was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates a project, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">The id or title is unusable.</exception>
    public static Project Create(string id, string title, DateTimeOffset createdAt) =>
        new(
            ValidateId(id),
            TextValue.Required(title, nameof(title), "Project title", TitleMaxLength),
            createdAt);

    /// <summary>
    /// Validates and trims a project id. Ids are lowercase slugs because they are
    /// also a directory name on case-insensitive file systems.
    /// </summary>
    /// <exception cref="ArgumentException">The id is blank or not a slug.</exception>
    public static string ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Project id is required.", nameof(id));
        }

        var trimmed = id.Trim();
        if (trimmed.Length > IdMaxLength)
        {
            throw new ArgumentException(
                $"Project id must be at most {IdMaxLength} characters; it is {trimmed.Length}.",
                nameof(id));
        }

        if (!IdPattern.IsMatch(trimmed))
        {
            throw new ArgumentException(
                "Project id must contain only lowercase letters, digits and hyphens, "
                + "and must start and end with a letter or digit.",
                nameof(id));
        }

        return trimmed;
    }
}
