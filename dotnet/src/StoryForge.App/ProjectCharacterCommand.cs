using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App;

/// <summary>
/// The character fields the console can set. A null member was not supplied;
/// an empty text value or an all-blank list clears the stored value.
/// </summary>
public sealed record CharacterEdit(
    string? Name = null,
    string? Appearance = null,
    string? Voice = null,
    string? Personality = null,
    string? Background = null,
    IReadOnlyList<string>? Motivations = null,
    IReadOnlyList<string>? Knowledge = null);

/// <summary>A relationship to set, addressed by target id and kind.</summary>
public sealed record CharacterRelationshipEdit(
    string TargetCharacterId,
    string Kind,
    string? Description = null);

/// <summary>
/// One episode or scene state to set. A null list keeps the stored list for that
/// scope; an all-blank one clears it.
/// </summary>
public sealed record CharacterStateEdit(
    string EpisodeId,
    int? SceneNumber = null,
    IReadOnlyList<string>? Clothing = null,
    IReadOnlyList<string>? Injuries = null,
    IReadOnlyList<string>? TemporaryKnowledge = null);

/// <summary>
/// Creates, lists, shows, updates and deletes story-bible characters, sets and
/// clears their relationships and temporary state, and prints them. Every write
/// loads the bible for writing so an older project migrates first, and saves
/// it through <see cref="SqliteProjectStore.SaveStoryBibleAsync"/>.
/// </summary>
public sealed class ProjectCharacterCommand
{
    private readonly SqliteProjectStore _store;
    private readonly TimeProvider _clock;

    public ProjectCharacterCommand(SqliteProjectStore store, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);

        _store = store;
        _clock = clock;
    }

    /// <summary>Appends a character to the project story bible.</summary>
    /// <exception cref="InvalidDataException">
    /// The project or a character field is unusable, or the id already exists.
    /// </exception>
    public async Task<int> CreateAsync(
        string projectId,
        string characterId,
        CharacterEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        if (bible.FindCharacter(characterId) is not null)
        {
            throw new InvalidDataException(
                $"Character '{characterId}' already exists in project '{projectId}'.");
        }

        var character = Character.Create(
            characterId,
            edit.Name ?? throw new InvalidDataException("A character name is required."),
            _clock.GetUtcNow(),
            edit.Appearance,
            edit.Voice,
            edit.Personality,
            edit.Background,
            edit.Motivations is null ? null : ClearIfBlank(edit.Motivations),
            edit.Knowledge is null ? null : ClearIfBlank(edit.Knowledge));
        await _store
            .SaveStoryBibleAsync(projectId, bible.WithCharacter(character), cancellationToken)
            .ConfigureAwait(false);

        await WriteCreatedAsync(output, projectId, character).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints one row per character, in story-bible order.</summary>
    public async Task<int> ListAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"count: {bible.Characters.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync("id\tname\trelationships\tstates").ConfigureAwait(false);

        foreach (var character in bible.Characters)
        {
            await output.WriteLineAsync(
                    $"{character.Id}\t{character.Name}\t"
                    + $"{character.Relationships.Count.ToString(CultureInfo.InvariantCulture)}\t"
                    + character.States.Count.ToString(CultureInfo.InvariantCulture))
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// Prints one character with its relationships and temporary state. When an
    /// episode is given, also prints the state in effect there and its origin.
    /// </summary>
    /// <exception cref="InvalidDataException">The character does not exist.</exception>
    public async Task<int> ShowAsync(
        string projectId,
        string characterId,
        TextWriter output,
        string? episodeId = null,
        int? sceneNumber = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var character = Require(bible, projectId, characterId);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"name: {character.Name}").ConfigureAwait(false);
        await WriteOptionalAsync(output, "appearance", character.Appearance).ConfigureAwait(false);
        await WriteOptionalAsync(output, "voice", character.Voice).ConfigureAwait(false);
        await WriteOptionalAsync(output, "personality", character.Personality)
            .ConfigureAwait(false);
        await WriteOptionalAsync(output, "background", character.Background)
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"created: {character.CreatedAt.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await WriteListAsync(output, "motivations", character.Motivations, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(output, "knowledge", character.Knowledge, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(
                output,
                "relationships",
                character.Relationships,
                relationship => relationship.Description is null
                    ? $"{relationship.TargetCharacterId}\t{relationship.Kind}"
                    : $"{relationship.TargetCharacterId}\t{relationship.Kind}\t"
                        + relationship.Description)
            .ConfigureAwait(false);
        await WriteListAsync(
                output,
                "states",
                character.States,
                state => $"{state.EpisodeId}\t{SceneLabel(state.SceneNumber)}"
                    + $"\tclothing: {state.Clothing.Count.ToString(CultureInfo.InvariantCulture)}, "
                    + $"injuries: {state.Injuries.Count.ToString(CultureInfo.InvariantCulture)}, "
                    + $"knowledge: "
                    + state.TemporaryKnowledge.Count.ToString(CultureInfo.InvariantCulture))
            .ConfigureAwait(false);

        if (episodeId is not null)
        {
            await WriteResolvedStateAsync(output, character, episodeId, sceneNumber)
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// Replaces the supplied fields and keeps the id, creation time, position,
    /// relationships and states.
    /// </summary>
    /// <exception cref="InvalidDataException">The character does not exist or a field is unusable.</exception>
    public async Task<int> UpdateAsync(
        string projectId,
        string characterId,
        CharacterEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var existing = Require(bible, projectId, characterId);

        var updated = Character.Create(
            existing.Id,
            edit.Name ?? existing.Name,
            existing.CreatedAt,
            edit.Appearance ?? existing.Appearance,
            edit.Voice ?? existing.Voice,
            edit.Personality ?? existing.Personality,
            edit.Background ?? existing.Background,
            edit.Motivations is null ? existing.Motivations : ClearIfBlank(edit.Motivations),
            edit.Knowledge is null ? existing.Knowledge : ClearIfBlank(edit.Knowledge),
            existing.Relationships,
            existing.States);
        await _store
            .SaveStoryBibleAsync(projectId, bible.WithCharacter(updated), cancellationToken)
            .ConfigureAwait(false);

        await WriteCreatedAsync(output, projectId, updated).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Removes a character and every relationship that names it.</summary>
    /// <exception cref="InvalidDataException">The character does not exist.</exception>
    public async Task<int> DeleteAsync(
        string projectId,
        string characterId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var character = Require(bible, projectId, characterId);
        var before = bible.Characters.Sum(item => item.Relationships.Count);
        var kept = bible.WithoutCharacter(character.Id);
        var after = kept.Characters.Sum(item => item.Relationships.Count);

        await _store
            .SaveStoryBibleAsync(projectId, kept, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"relationships removed: "
                + $"{(before - after).ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Adds a relationship, or updates the description of an existing one with
    /// the same target and kind. An omitted description keeps the stored one;
    /// an empty description clears it.
    /// </summary>
    /// <exception cref="InvalidDataException">A character does not exist.</exception>
    public async Task<int> RelateAsync(
        string projectId,
        string characterId,
        CharacterRelationshipEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var character = Require(bible, projectId, characterId);
        if (bible.FindCharacter(edit.TargetCharacterId) is null)
        {
            throw new InvalidDataException(
                $"Character '{edit.TargetCharacterId}' does not exist in project '{projectId}'.");
        }

        var existing = character.FindRelationship(edit.TargetCharacterId, edit.Kind);
        var relationship = CharacterRelationship.Create(
            edit.TargetCharacterId,
            edit.Kind,
            edit.Description ?? existing?.Description);
        await _store
            .SaveStoryBibleAsync(
                projectId,
                bible.WithCharacter(character.WithRelationship(relationship)),
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"relationship: {relationship.TargetCharacterId}\t"
                + (existing?.Kind ?? relationship.Kind))
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>Removes a relationship addressed by target id and kind.</summary>
    /// <exception cref="InvalidDataException">The character or relationship does not exist.</exception>
    public async Task<int> UnrelateAsync(
        string projectId,
        string characterId,
        CharacterRelationshipEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var character = Require(bible, projectId, characterId);
        var existing = character.FindRelationship(edit.TargetCharacterId, edit.Kind)
            ?? throw new InvalidDataException(
                $"Character '{character.Id}' has no '{edit.Kind.Trim()}' relationship to "
                + $"'{edit.TargetCharacterId.Trim()}' in project '{projectId}'.");

        await _store
            .SaveStoryBibleAsync(
                projectId,
                bible.WithCharacter(
                    character.WithoutRelationship(existing.TargetCharacterId, existing.Kind)),
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"removed: {existing.TargetCharacterId}\t{existing.Kind}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Sets the state for one episode or scene, replacing the whole state there
    /// while keeping the lists whose options were omitted.
    /// </summary>
    /// <exception cref="InvalidDataException">The character does not exist.</exception>
    public async Task<int> SetStateAsync(
        string projectId,
        string characterId,
        CharacterStateEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var character = Require(bible, projectId, characterId);
        var existing = character.FindState(edit.EpisodeId, edit.SceneNumber);
        var state = CharacterState.Create(
            existing?.EpisodeId ?? edit.EpisodeId,
            edit.SceneNumber,
            Merge(edit.Clothing, existing?.Clothing),
            Merge(edit.Injuries, existing?.Injuries),
            Merge(edit.TemporaryKnowledge, existing?.TemporaryKnowledge));

        await _store
            .SaveStoryBibleAsync(
                projectId,
                bible.WithCharacter(character.WithState(state)),
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"state: {state.EpisodeId}\t{SceneLabel(state.SceneNumber)}")
            .ConfigureAwait(false);
        await WriteStateListsAsync(output, state).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Removes the state for one episode or scene.</summary>
    /// <exception cref="InvalidDataException">The character or state does not exist.</exception>
    public async Task<int> ClearStateAsync(
        string projectId,
        string characterId,
        CharacterStateEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var character = Require(bible, projectId, characterId);
        var existing = character.FindState(edit.EpisodeId, edit.SceneNumber)
            ?? throw new InvalidDataException(
                $"Character '{character.Id}' has no state for '{edit.EpisodeId}'"
                + (edit.SceneNumber is int scene ? $" scene {scene}" : string.Empty)
                + $" in project '{projectId}'.");

        await _store
            .SaveStoryBibleAsync(
                projectId,
                bible.WithCharacter(character.WithoutState(existing.EpisodeId, existing.SceneNumber)),
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"removed: {existing.EpisodeId}\t{SceneLabel(existing.SceneNumber)}")
            .ConfigureAwait(false);
        return 0;
    }

    private static Character Require(StoryBible bible, string projectId, string characterId) =>
        bible.FindCharacter(characterId)
        ?? throw new InvalidDataException(
            $"Character '{characterId}' does not exist in project '{projectId}'.");

    /// <summary>An option holding only blank values clears the list.</summary>
    private static IReadOnlyList<string> ClearIfBlank(IReadOnlyList<string> supplied) =>
        supplied.All(string.IsNullOrWhiteSpace) ? Array.Empty<string>() : supplied;

    private static IReadOnlyList<string> Merge(
        IReadOnlyList<string>? supplied,
        IReadOnlyList<string>? current) =>
        supplied is null ? current ?? Array.Empty<string>() : ClearIfBlank(supplied);

    private static string SceneLabel(int? sceneNumber) =>
        sceneNumber is int scene ? $"scene {scene}" : "whole episode";

    private static async Task WriteResolvedStateAsync(
        TextWriter output,
        Character character,
        string episodeId,
        int? sceneNumber)
    {
        var resolved = character.ResolveState(episodeId, sceneNumber);
        if (resolved is null)
        {
            await output.WriteLineAsync("state: none").ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync(
                $"state: {resolved.State.EpisodeId}\t{SceneLabel(resolved.State.SceneNumber)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"origin: {OriginLabel(resolved)}").ConfigureAwait(false);
        await WriteStateListsAsync(output, resolved.State).ConfigureAwait(false);
    }

    private static async Task WriteStateListsAsync(TextWriter output, CharacterState state)
    {
        await WriteListAsync(output, "clothing", state.Clothing, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(output, "injuries", state.Injuries, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(
                output, "temporary knowledge", state.TemporaryKnowledge, entry => entry)
            .ConfigureAwait(false);
    }

    private static string OriginLabel(ResolvedCharacterState resolved) =>
        resolved.Origin switch
        {
            CharacterStateOrigin.EarlierScene =>
                $"inherited from {SceneLabel(resolved.State.SceneNumber)}",
            CharacterStateOrigin.WholeEpisode => "whole episode",
            _ => "exact",
        };

    private static async Task WriteCreatedAsync(
        TextWriter output,
        string projectId,
        Character character)
    {
        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"character: {character.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"name: {character.Name}").ConfigureAwait(false);
    }

    private static async Task WriteOptionalAsync(TextWriter output, string label, string? value) =>
        await output.WriteLineAsync($"{label}: {value ?? "(none)"}").ConfigureAwait(false);

    private static async Task WriteListAsync<T>(
        TextWriter output,
        string label,
        IReadOnlyList<T> items,
        Func<T, string> render)
    {
        await output.WriteLineAsync(
                $"{label}: {items.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        foreach (var item in items)
        {
            await output.WriteLineAsync($"  * {render(item)}").ConfigureAwait(false);
        }
    }
}
