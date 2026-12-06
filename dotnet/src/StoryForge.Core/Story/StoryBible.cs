namespace StoryForge.Core.Story;

/// <summary>
/// A project's story bible. Characters are unique by id and, case-insensitively,
/// by name; every relationship points at a character in the same bible.
/// </summary>
public sealed record StoryBible
{
    /// <summary>Story-bible content schema version understood by this build.</summary>
    public const int CurrentSchemaVersion = 1;

    private StoryBible(IReadOnlyList<Character> characters)
    {
        Characters = characters;
    }

    /// <summary>Characters in the order supplied to <see cref="Create"/>.</summary>
    public IReadOnlyList<Character> Characters { get; }

    /// <summary>An empty story bible.</summary>
    public static StoryBible Empty { get; } = new(Array.Empty<Character>());

    /// <summary>Creates a story bible, or throws when its characters conflict.</summary>
    /// <exception cref="ArgumentException">
    /// A character is null, an id or name appears more than once, or a
    /// relationship targets a missing character.
    /// </exception>
    public static StoryBible Create(IEnumerable<Character>? characters = null)
    {
        if (characters is null)
        {
            return Empty;
        }

        var items = characters.ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var character in items)
        {
            if (character is null)
            {
                throw new ArgumentException(
                    "Characters cannot contain null entries.",
                    nameof(characters));
            }

            if (!ids.Add(character.Id))
            {
                throw new ArgumentException(
                    $"Character id '{character.Id}' appears more than once.",
                    nameof(characters));
            }

            if (!names.Add(character.Name))
            {
                throw new ArgumentException(
                    $"Character name '{character.Name}' appears more than once.",
                    nameof(characters));
            }
        }

        foreach (var character in items)
        {
            foreach (var relationship in character.Relationships)
            {
                if (!ids.Contains(relationship.TargetCharacterId))
                {
                    throw new ArgumentException(
                        $"Character '{character.Id}' relates to missing character "
                        + $"'{relationship.TargetCharacterId}'.",
                        nameof(characters));
                }
            }
        }

        return new StoryBible(Array.AsReadOnly(items));
    }

    /// <summary>
    /// Returns a bible with the character appended, or with the character that
    /// shares its id replaced in place so the stored order is preserved.
    /// </summary>
    /// <exception cref="ArgumentException">The result would break a bible rule.</exception>
    public StoryBible WithCharacter(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);

        var characters = Characters.ToList();
        var index = characters.FindIndex(
            existing => string.Equals(existing.Id, character.Id, StringComparison.Ordinal));
        if (index < 0)
        {
            characters.Add(character);
        }
        else
        {
            characters[index] = character;
        }

        return Create(characters);
    }

    /// <summary>
    /// Returns a bible without the character and without every relationship that
    /// targets it, so the remaining characters stay valid.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No character has that id.</exception>
    public StoryBible WithoutCharacter(string id)
    {
        var removed = GetCharacter(id);
        return Create(Characters
            .Where(character => !string.Equals(
                character.Id, removed.Id, StringComparison.Ordinal))
            .Select(character => character.Relationships.Any(
                relationship => string.Equals(
                    relationship.TargetCharacterId, removed.Id, StringComparison.Ordinal))
                ? character.WithRelationships(character.Relationships.Where(
                    relationship => !string.Equals(
                        relationship.TargetCharacterId, removed.Id, StringComparison.Ordinal)))
                : character));
    }

    /// <summary>Finds a character by its stable id.</summary>
    /// <exception cref="KeyNotFoundException">No character has that id.</exception>
    public Character GetCharacter(string id) =>
        FindCharacter(id)
        ?? throw new KeyNotFoundException(
            $"Character '{id}' does not exist in the story bible.");

    /// <summary>Finds a character by id without throwing when it is absent.</summary>
    public Character? FindCharacter(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Characters.FirstOrDefault(
            character => string.Equals(character.Id, id.Trim(), StringComparison.Ordinal));
    }
}
