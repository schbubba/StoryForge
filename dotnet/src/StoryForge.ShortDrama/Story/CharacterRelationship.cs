using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Story;

/// <summary>
/// A permanent relationship from one character to another, addressed by the
/// target's stable character id.
/// </summary>
public sealed record CharacterRelationship
{
    /// <summary>Longest accepted relationship kind.</summary>
    public const int KindMaxLength = 100;

    /// <summary>Longest accepted relationship description.</summary>
    public const int DescriptionMaxLength = 500;

    private CharacterRelationship(string targetCharacterId, string kind, string? description)
    {
        TargetCharacterId = targetCharacterId;
        Kind = kind;
        Description = description;
    }

    /// <summary>Stable id of the related character.</summary>
    public string TargetCharacterId { get; }

    /// <summary>Relationship category, for example "sister" or "former partner".</summary>
    public string Kind { get; }

    /// <summary>Optional detail about the relationship.</summary>
    public string? Description { get; }

    /// <summary>Creates a relationship, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">The target id is not a slug or a field is too long.</exception>
    public static CharacterRelationship Create(
        string targetCharacterId,
        string kind,
        string? description = null) =>
        new(
            SlugId.Validate(targetCharacterId, nameof(targetCharacterId), "Related character id"),
            TextValue.Required(kind, nameof(kind), "Relationship kind", KindMaxLength),
            TextValue.Optional(
                description,
                nameof(description),
                "Relationship description",
                DescriptionMaxLength));
}
