using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Story;

/// <summary>
/// A persistent place in the story bible: a fixed description, the props and
/// conditions that define it, the characters tied to it, and a change history
/// that records story events without rewriting the description.
/// </summary>
public sealed record Location
{
    /// <summary>Longest accepted location name.</summary>
    public const int NameMaxLength = 100;

    /// <summary>Longest accepted description, layout or atmosphere text.</summary>
    public const int DetailMaxLength = 2_000;

    /// <summary>Longest accepted prop or condition entry.</summary>
    public const int EntryMaxLength = 200;

    /// <summary>Most props one location may carry.</summary>
    public const int MaxProps = 50;

    /// <summary>Most conditions one location may carry.</summary>
    public const int MaxConditions = 20;

    /// <summary>Most characters one location may be tied to.</summary>
    public const int MaxCharacters = 50;

    /// <summary>Most changes one location's history may hold.</summary>
    public const int MaxChanges = 200;

    private Location(
        string id,
        string name,
        string? description,
        string? layout,
        string? atmosphere,
        IReadOnlyList<string> props,
        IReadOnlyList<string> conditions,
        IReadOnlyList<string> characterIds,
        IReadOnlyList<LocationChange> changes,
        DateTimeOffset createdAt)
    {
        Id = id;
        Name = name;
        Description = description;
        Layout = layout;
        Atmosphere = atmosphere;
        Props = props;
        Conditions = conditions;
        CharacterIds = characterIds;
        Changes = changes;
        CreatedAt = createdAt;
    }

    /// <summary>Stable, project-local location identifier.</summary>
    public string Id { get; }

    /// <summary>Location name, trimmed and unique within the story bible.</summary>
    public string Name { get; }

    /// <summary>What the place is, or <see langword="null"/>.</summary>
    public string? Description { get; }

    /// <summary>How the place is laid out, or <see langword="null"/>.</summary>
    public string? Layout { get; }

    /// <summary>Its atmosphere, or <see langword="null"/>.</summary>
    public string? Atmosphere { get; }

    /// <summary>Props that belong to the place, in supplied order.</summary>
    public IReadOnlyList<string> Props { get; }

    /// <summary>Conditions in effect there, in supplied order.</summary>
    public IReadOnlyList<string> Conditions { get; }

    /// <summary>Ids of the characters tied to the place, in supplied order.</summary>
    public IReadOnlyList<string> CharacterIds { get; }

    /// <summary>Recorded changes, oldest first.</summary>
    public IReadOnlyList<LocationChange> Changes { get; }

    /// <summary>When the location was created, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates a location, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">
    /// The id or name is unusable, a character id is not a slug or appears twice,
    /// or a change entry is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">A list count is too large.</exception>
    public static Location Create(
        string id,
        string name,
        DateTimeOffset createdAt,
        string? description = null,
        string? layout = null,
        string? atmosphere = null,
        IEnumerable<string>? props = null,
        IEnumerable<string>? conditions = null,
        IEnumerable<string>? characterIds = null,
        IEnumerable<LocationChange>? changes = null)
    {
        var safeId = SlugId.Validate(id, nameof(id), "Location id");

        return new Location(
            safeId,
            TextValue.Required(name, nameof(name), "Location name", NameMaxLength),
            TextValue.Optional(
                description,
                nameof(description),
                "Location description",
                DetailMaxLength),
            TextValue.Optional(layout, nameof(layout), "Location layout", DetailMaxLength),
            TextValue.Optional(
                atmosphere,
                nameof(atmosphere),
                "Location atmosphere",
                DetailMaxLength),
            StoryList.Validate(props, nameof(props), "Prop", MaxProps, EntryMaxLength),
            StoryList.Validate(
                conditions,
                nameof(conditions),
                "Condition",
                MaxConditions,
                EntryMaxLength),
            ValidateCharacterIds(characterIds, safeId),
            ValidateChanges(changes),
            createdAt);
    }

    /// <summary>Returns a copy with one change appended to the history.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The history is already full.</exception>
    public Location WithChange(LocationChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Changes.Count >= MaxChanges)
        {
            throw new ArgumentOutOfRangeException(
                nameof(change),
                Changes.Count,
                $"At most {MaxChanges} changes are accepted.");
        }

        return Copy(changes: Changes.Append(change));
    }

    /// <summary>Returns a copy tied to the supplied characters instead.</summary>
    public Location WithCharacters(IEnumerable<string> characterIds)
    {
        ArgumentNullException.ThrowIfNull(characterIds);
        return Copy(characterIds: characterIds);
    }

    private Location Copy(
        IEnumerable<string>? characterIds = null,
        IEnumerable<LocationChange>? changes = null) =>
        Create(
            Id,
            Name,
            CreatedAt,
            Description,
            Layout,
            Atmosphere,
            Props,
            Conditions,
            characterIds ?? CharacterIds,
            changes ?? Changes);

    private static IReadOnlyList<string> ValidateCharacterIds(
        IEnumerable<string>? characterIds,
        string locationId)
    {
        if (characterIds is null)
        {
            return Array.Empty<string>();
        }

        var items = characterIds.ToArray();
        if (items.Length > MaxCharacters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(characterIds),
                items.Length,
                $"At most {MaxCharacters} characters are accepted.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(items.Length);
        foreach (var id in items)
        {
            var safeId = SlugId.Validate(id, nameof(characterIds), "Location character id");
            if (!seen.Add(safeId))
            {
                throw new ArgumentException(
                    $"Character id '{safeId}' appears more than once in location '{locationId}'.",
                    nameof(characterIds));
            }

            result.Add(safeId);
        }

        return result.AsReadOnly();
    }

    private static IReadOnlyList<LocationChange> ValidateChanges(
        IEnumerable<LocationChange>? changes)
    {
        if (changes is null)
        {
            return Array.Empty<LocationChange>();
        }

        var items = changes.ToArray();
        if (items.Length > MaxChanges)
        {
            throw new ArgumentOutOfRangeException(
                nameof(changes),
                items.Length,
                $"At most {MaxChanges} changes are accepted.");
        }

        if (items.Any(change => change is null))
        {
            throw new ArgumentException("Changes cannot contain null entries.", nameof(changes));
        }

        return Array.AsReadOnly(items);
    }
}
