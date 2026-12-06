using StoryForge.Core.Common;

namespace StoryForge.Core.Story;

/// <summary>
/// A persistent project character. Permanent traits live here; clothing,
/// injuries and knowledge that change during an episode live in
/// <see cref="States"/> instead.
/// </summary>
public sealed record Character
{
    /// <summary>Longest accepted character name.</summary>
    public const int NameMaxLength = 100;

    /// <summary>Longest accepted appearance, voice, personality or background text.</summary>
    public const int DescriptionMaxLength = 2_000;

    /// <summary>Longest accepted motivation, knowledge or state entry.</summary>
    public const int EntryMaxLength = 500;

    /// <summary>Most motivations one character may carry.</summary>
    public const int MaxMotivations = 20;

    /// <summary>Most permanent knowledge entries one character may carry.</summary>
    public const int MaxKnowledge = 50;

    /// <summary>Most relationships one character may carry.</summary>
    public const int MaxRelationships = 50;

    /// <summary>Most episode or scene states one character may carry.</summary>
    public const int MaxStates = 100;

    private Character(
        string id,
        string name,
        string? appearance,
        string? voice,
        string? personality,
        string? background,
        IReadOnlyList<string> motivations,
        IReadOnlyList<string> knowledge,
        IReadOnlyList<CharacterRelationship> relationships,
        IReadOnlyList<CharacterState> states,
        DateTimeOffset createdAt)
    {
        Id = id;
        Name = name;
        Appearance = appearance;
        Voice = voice;
        Personality = personality;
        Background = background;
        Motivations = motivations;
        Knowledge = knowledge;
        Relationships = relationships;
        States = states;
        CreatedAt = createdAt;
    }

    /// <summary>Stable, project-local character identifier.</summary>
    public string Id { get; }

    /// <summary>Character name, trimmed and unique within the story bible.</summary>
    public string Name { get; }

    /// <summary>Physical description, or <see langword="null"/>.</summary>
    public string? Appearance { get; }

    /// <summary>Voice and speech notes, or <see langword="null"/>.</summary>
    public string? Voice { get; }

    /// <summary>Personality notes, or <see langword="null"/>.</summary>
    public string? Personality { get; }

    /// <summary>History and background, or <see langword="null"/>.</summary>
    public string? Background { get; }

    /// <summary>Permanent motivations, in supplied order.</summary>
    public IReadOnlyList<string> Motivations { get; }

    /// <summary>Permanent knowledge, in supplied order.</summary>
    public IReadOnlyList<string> Knowledge { get; }

    /// <summary>Permanent relationships to other characters, in supplied order.</summary>
    public IReadOnlyList<CharacterRelationship> Relationships { get; }

    /// <summary>Episode- and scene-specific temporary state, in supplied order.</summary>
    public IReadOnlyList<CharacterState> States { get; }

    /// <summary>When the character was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates a character, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">
    /// The id, name or a text field is unusable, a relationship targets this
    /// character, a relationship is duplicated, or two states share a scope.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">A list or field count is too large.</exception>
    public static Character Create(
        string id,
        string name,
        DateTimeOffset createdAt,
        string? appearance = null,
        string? voice = null,
        string? personality = null,
        string? background = null,
        IEnumerable<string>? motivations = null,
        IEnumerable<string>? knowledge = null,
        IEnumerable<CharacterRelationship>? relationships = null,
        IEnumerable<CharacterState>? states = null)
    {
        var safeId = SlugId.Validate(id, nameof(id), "Character id");
        var relationshipList = ValidateRelationships(safeId, relationships);
        var stateList = ValidateStates(states);

        return new Character(
            safeId,
            TextValue.Required(name, nameof(name), "Character name", NameMaxLength),
            TextValue.Optional(
                appearance,
                nameof(appearance),
                "Character appearance",
                DescriptionMaxLength),
            TextValue.Optional(voice, nameof(voice), "Character voice", DescriptionMaxLength),
            TextValue.Optional(
                personality,
                nameof(personality),
                "Character personality",
                DescriptionMaxLength),
            TextValue.Optional(
                background,
                nameof(background),
                "Character background",
                DescriptionMaxLength),
            StoryList.Validate(
                motivations,
                nameof(motivations),
                "Motivation",
                MaxMotivations,
                EntryMaxLength),
            StoryList.Validate(
                knowledge,
                nameof(knowledge),
                "Knowledge",
                MaxKnowledge,
                EntryMaxLength),
            relationshipList,
            stateList,
            createdAt);
    }

    /// <summary>
    /// Returns a copy with the relationships replaced. The id, creation time,
    /// traits and states are preserved.
    /// </summary>
    public Character WithRelationships(IEnumerable<CharacterRelationship>? relationships) =>
        Create(
            Id,
            Name,
            CreatedAt,
            Appearance,
            Voice,
            Personality,
            Background,
            Motivations,
            Knowledge,
            relationships,
            States);

    private static IReadOnlyList<CharacterRelationship> ValidateRelationships(
        string characterId,
        IEnumerable<CharacterRelationship>? relationships)
    {
        if (relationships is null)
        {
            return Array.Empty<CharacterRelationship>();
        }

        var items = relationships.ToArray();
        if (items.Length > MaxRelationships)
        {
            throw new ArgumentOutOfRangeException(
                nameof(relationships),
                items.Length,
                $"At most {MaxRelationships} relationships are accepted.");
        }

        var seen = new HashSet<(string, string)>();
        foreach (var relationship in items)
        {
            if (relationship is null)
            {
                throw new ArgumentException(
                    "Relationships cannot contain null entries.",
                    nameof(relationships));
            }

            if (string.Equals(
                relationship.TargetCharacterId,
                characterId,
                StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Character '{characterId}' cannot relate to itself.",
                    nameof(relationships));
            }

            if (!seen.Add((relationship.TargetCharacterId, relationship.Kind)))
            {
                throw new ArgumentException(
                    $"Relationship to '{relationship.TargetCharacterId}' "
                    + $"with kind '{relationship.Kind}' appears more than once.",
                    nameof(relationships));
            }
        }

        return Array.AsReadOnly(items);
    }

    private static IReadOnlyList<CharacterState> ValidateStates(
        IEnumerable<CharacterState>? states)
    {
        if (states is null)
        {
            return Array.Empty<CharacterState>();
        }

        var items = states.ToArray();
        if (items.Length > MaxStates)
        {
            throw new ArgumentOutOfRangeException(
                nameof(states),
                items.Length,
                $"At most {MaxStates} character states are accepted.");
        }

        var seen = new HashSet<(string, int?)>();
        foreach (var state in items)
        {
            if (state is null)
            {
                throw new ArgumentException(
                    "States cannot contain null entries.",
                    nameof(states));
            }

            if (!seen.Add((state.EpisodeId, state.SceneNumber)))
            {
                var scope = state.SceneNumber is int scene
                    ? $"episode '{state.EpisodeId}' scene {scene}"
                    : $"episode '{state.EpisodeId}'";
                throw new ArgumentException(
                    $"Character state for {scope} appears more than once.",
                    nameof(states));
            }
        }

        return Array.AsReadOnly(items);
    }
}
