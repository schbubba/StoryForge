namespace StoryForge.Core.Projects;

/// <summary>Checks the safe project fields before they are stored.</summary>
public static class ProjectValidation
{
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 2000;

    /// <summary>Returns the trimmed name, or throws when it is empty or too long.</summary>
    public static string Name(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A project name is required.", nameof(name));
        }

        var trimmed = name.Trim();
        if (trimmed.Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"A project name can have at most {MaxNameLength} characters.",
                nameof(name));
        }

        return trimmed;
    }

    /// <summary>Returns the trimmed description, or null when it is empty.</summary>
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
                $"A project description can have at most {MaxDescriptionLength} characters.",
                nameof(description));
        }

        return trimmed;
    }
}
