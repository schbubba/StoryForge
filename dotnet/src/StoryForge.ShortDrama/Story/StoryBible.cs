namespace StoryForge.ShortDrama.Story;

/// <summary>
/// A project's story bible. Characters and locations are unique by id and,
/// case-insensitively, by name; every relationship points at a character in the
/// same bible and every location's character ids exist there. Canon facts are
/// unique by id, and their supersede links form an acyclic chain inside the bible.
/// </summary>
public sealed record StoryBible
{
    /// <summary>Story-bible content schema version understood by this build.</summary>
    public const int CurrentSchemaVersion = 1;

    private StoryBible(
        IReadOnlyList<Character> characters,
        IReadOnlyList<Location> locations,
        IReadOnlyList<CanonFact> canonFacts)
    {
        Characters = characters;
        Locations = locations;
        CanonFacts = canonFacts;
    }

    /// <summary>Characters in the order supplied to <see cref="Create"/>.</summary>
    public IReadOnlyList<Character> Characters { get; }

    /// <summary>Locations in the order supplied to <see cref="Create"/>.</summary>
    public IReadOnlyList<Location> Locations { get; }

    /// <summary>Canon facts in the order supplied to <see cref="Create"/>.</summary>
    public IReadOnlyList<CanonFact> CanonFacts { get; }

    /// <summary>An empty story bible.</summary>
    public static StoryBible Empty { get; } =
        new(Array.Empty<Character>(), Array.Empty<Location>(), Array.Empty<CanonFact>());

    /// <summary>Creates a story bible, or throws when its entries conflict.</summary>
    /// <exception cref="ArgumentException">
    /// A character, location or fact is null, an id or name appears more than once,
    /// a relationship targets a missing character, a location names a missing
    /// character, or canon supersede links are missing, self-referential or cyclic.
    /// </exception>
    public static StoryBible Create(
        IEnumerable<Character>? characters = null,
        IEnumerable<Location>? locations = null,
        IEnumerable<CanonFact>? canonFacts = null)
    {
        var items = characters?.ToArray() ?? Array.Empty<Character>();
        var places = locations?.ToArray() ?? Array.Empty<Location>();
        var facts = canonFacts?.ToArray() ?? Array.Empty<CanonFact>();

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

        var locationIds = new HashSet<string>(StringComparer.Ordinal);
        var locationNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var location in places)
        {
            if (location is null)
            {
                throw new ArgumentException(
                    "Locations cannot contain null entries.",
                    nameof(locations));
            }

            if (!locationIds.Add(location.Id))
            {
                throw new ArgumentException(
                    $"Location id '{location.Id}' appears more than once.",
                    nameof(locations));
            }

            if (!locationNames.Add(location.Name))
            {
                throw new ArgumentException(
                    $"Location name '{location.Name}' appears more than once.",
                    nameof(locations));
            }
        }

        foreach (var location in places)
        {
            foreach (var characterId in location.CharacterIds)
            {
                if (!ids.Contains(characterId))
                {
                    throw new ArgumentException(
                        $"Location '{location.Id}' names missing character "
                        + $"'{characterId}'.",
                        nameof(locations));
                }
            }
        }

        var factIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fact in facts)
        {
            if (fact is null)
            {
                throw new ArgumentException(
                    "Canon facts cannot contain null entries.",
                    nameof(canonFacts));
            }

            if (!factIds.Add(fact.Id))
            {
                throw new ArgumentException(
                    $"Canon fact id '{fact.Id}' appears more than once.",
                    nameof(canonFacts));
            }
        }

        var factsById = facts.ToDictionary(fact => fact.Id, StringComparer.Ordinal);
        foreach (var fact in facts)
        {
            if (fact.SupersedesId is null)
            {
                continue;
            }

            if (string.Equals(fact.SupersedesId, fact.Id, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Canon fact '{fact.Id}' cannot supersede itself.",
                    nameof(canonFacts));
            }

            if (!factsById.ContainsKey(fact.SupersedesId))
            {
                throw new ArgumentException(
                    $"Canon fact '{fact.Id}' supersedes missing fact "
                    + $"'{fact.SupersedesId}'.",
                    nameof(canonFacts));
            }
        }

        // Two approved facts that supersede the same fact would make the
        // authoritative chain depend on storage order.
        var approvedSuccessors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fact in facts)
        {
            if (!fact.IsApproved || fact.SupersedesId is null)
            {
                continue;
            }

            if (approvedSuccessors.TryGetValue(fact.SupersedesId, out var existing))
            {
                throw new ArgumentException(
                    $"Canon facts '{existing}' and '{fact.Id}' are both approved and supersede "
                    + $"'{fact.SupersedesId}'.",
                    nameof(canonFacts));
            }

            approvedSuccessors[fact.SupersedesId] = fact.Id;
        }

        foreach (var fact in facts)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = fact;
            while (current.SupersedesId is not null)
            {
                if (!seen.Add(current.Id))
                {
                    throw new ArgumentException(
                        $"Canon supersede links form a cycle at '{current.Id}'.",
                        nameof(canonFacts));
                }

                current = factsById[current.SupersedesId];
            }
        }

        return new StoryBible(
            Array.AsReadOnly(items),
            Array.AsReadOnly(places),
            Array.AsReadOnly(facts));
    }

    /// <summary>
    /// Returns a bible with the character appended, or with the character that
    /// shares its id replaced in place so the stored order is preserved.
    /// </summary>
    /// <exception cref="ArgumentException">The result would break a bible rule.</exception>
    public StoryBible WithCharacter(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return Create(
            Replace(Characters, character, item => item.Id, character.Id),
            Locations,
            CanonFacts);
    }

    /// <summary>
    /// Returns a bible without the character, without every relationship that
    /// targets it and without the location links that name it.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No character has that id.</exception>
    public StoryBible WithoutCharacter(string id)
    {
        var removed = GetCharacter(id);
        var kept = Characters
            .Where(character => !string.Equals(
                character.Id, removed.Id, StringComparison.Ordinal))
            .Select(character => character.Relationships.Any(
                relationship => string.Equals(
                    relationship.TargetCharacterId, removed.Id, StringComparison.Ordinal))
                ? character.WithRelationships(character.Relationships.Where(
                    relationship => !string.Equals(
                        relationship.TargetCharacterId, removed.Id, StringComparison.Ordinal)))
                : character);
        var places = Locations.Select(location =>
            location.CharacterIds.Contains(removed.Id, StringComparer.Ordinal)
                ? location.WithCharacters(location.CharacterIds.Where(
                    characterId => !string.Equals(
                        characterId, removed.Id, StringComparison.Ordinal)))
                : location);

        return Create(kept, places, CanonFacts);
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

    /// <summary>
    /// Returns a bible with the location appended, or with the location that
    /// shares its id replaced in place so the stored order is preserved.
    /// </summary>
    /// <exception cref="ArgumentException">The result would break a bible rule.</exception>
    public StoryBible WithLocation(Location location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return Create(
            Characters,
            Replace(Locations, location, item => item.Id, location.Id),
            CanonFacts);
    }

    /// <summary>Returns a bible without the location.</summary>
    /// <exception cref="KeyNotFoundException">No location has that id.</exception>
    public StoryBible WithoutLocation(string id)
    {
        var removed = GetLocation(id);
        return Create(
            Characters,
            Locations.Where(location => !string.Equals(
                location.Id, removed.Id, StringComparison.Ordinal)),
            CanonFacts);
    }

    /// <summary>Finds a location by its stable id.</summary>
    /// <exception cref="KeyNotFoundException">No location has that id.</exception>
    public Location GetLocation(string id) =>
        FindLocation(id)
        ?? throw new KeyNotFoundException(
            $"Location '{id}' does not exist in the story bible.");

    /// <summary>Finds a location by id without throwing when it is absent.</summary>
    public Location? FindLocation(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Locations.FirstOrDefault(
            location => string.Equals(location.Id, id.Trim(), StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns a bible with the canon fact appended, or with the fact that shares
    /// its id replaced in place so the stored order is preserved.
    /// </summary>
    /// <exception cref="ArgumentException">The result would break a bible rule.</exception>
    public StoryBible WithCanonFact(CanonFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return Create(
            Characters,
            Locations,
            Replace(CanonFacts, fact, item => item.Id, fact.Id));
    }

    /// <summary>Finds a canon fact by its stable id.</summary>
    /// <exception cref="KeyNotFoundException">No fact has that id.</exception>
    public CanonFact GetCanonFact(string id) =>
        FindCanonFact(id)
        ?? throw new KeyNotFoundException(
            $"Canon fact '{id}' does not exist in the story bible.");

    /// <summary>Finds a canon fact by id without throwing when it is absent.</summary>
    public CanonFact? FindCanonFact(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return CanonFacts.FirstOrDefault(
            fact => string.Equals(fact.Id, id.Trim(), StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns the approved fact that directly supersedes the supplied fact, or
    /// <see langword="null" /> when none does. A proposed or rejected superseder
    /// leaves the supplied fact authoritative, and stored statuses are not
    /// rewritten. A bible cannot hold two approved direct superseders for one
    /// fact, so the answer is never ambiguous.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No fact has that id.</exception>
    public CanonFact? FindSuperseding(string id)
    {
        var fact = GetCanonFact(id);
        return CanonFacts.FirstOrDefault(
            candidate => candidate.IsApproved
                && string.Equals(
                    candidate.SupersedesId,
                    fact.Id,
                    StringComparison.Ordinal));
    }

    private static IEnumerable<T> Replace<T>(
        IReadOnlyList<T> items,
        T replacement,
        Func<T, string> idOf,
        string id)
    {
        var list = items.ToList();
        var index = list.FindIndex(item => string.Equals(idOf(item), id, StringComparison.Ordinal));
        if (index < 0)
        {
            list.Add(replacement);
        }
        else
        {
            list[index] = replacement;
        }

        return list;
    }
}
