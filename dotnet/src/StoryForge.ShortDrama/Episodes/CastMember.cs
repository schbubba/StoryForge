using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>One member of the episode's cast.</summary>
/// <remarks>
/// Only the name is required. Role and description are optional and trimmed;
/// blank values are treated as absent rather than sent empty.
/// </remarks>
public sealed record CastMember
{
    /// <summary>Longest accepted name.</summary>
    public const int NameMaxLength = 100;

    /// <summary>Longest accepted role.</summary>
    public const int RoleMaxLength = 100;

    /// <summary>Longest accepted description.</summary>
    public const int DescriptionMaxLength = 500;

    private CastMember(string name, string? role, string? description)
    {
        Name = name;
        Role = role;
        Description = description;
    }

    /// <summary>Character name, trimmed.</summary>
    public string Name { get; }

    /// <summary>Billing or story role, for example "protagonist", or <see langword="null"/>.</summary>
    public string? Role { get; }

    /// <summary>Voice or behaviour notes, or <see langword="null"/>.</summary>
    public string? Description { get; }

    /// <summary>Creates a cast member, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">The name is blank or a field is too long.</exception>
    public static CastMember Create(string name, string? role = null, string? description = null)
    {
        return new CastMember(
            TextValue.Required(name, nameof(name), "Cast member name", NameMaxLength),
            TextValue.Optional(role, nameof(role), "Cast member role", RoleMaxLength),
            TextValue.Optional(description, nameof(description), "Cast member description", DescriptionMaxLength));
    }
}
