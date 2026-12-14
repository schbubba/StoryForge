namespace StoryForge.Core.Projects;

/// <summary>Checks safe story-bible fields before they are stored.</summary>
public static class ProjectContentValidation
{
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 2000;

    /// <summary>Returns a trimmed name, or throws when it is empty or too long.</summary>
    public static string Name(string? name, string kind)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException($"A {kind} name is required.", nameof(name));
        }

        var trimmed = name.Trim();
        if (trimmed.Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"A {kind} name can have at most {MaxNameLength} characters.",
                nameof(name));
        }

        return trimmed;
    }

    /// <summary>Returns a trimmed description, or null when it is empty.</summary>
    public static string? Description(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var trimmed = description.Trim();
        if (trimmed.Length > MaxDescriptionLength)
        {
            throw new ArgumentException(
                $"A description can have at most {MaxDescriptionLength} characters.",
                nameof(description));
        }

        return trimmed;
    }
}
