using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Story;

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

/// <summary>
/// Creates, lists, shows, updates and deletes story-bible characters. Every
/// write loads the bible for writing so a schema-4 project migrates first, and
/// saves it through <see cref="SqliteProjectStore.SaveStoryBibleAsync"/>.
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

    /// <summary>Prints one character with its relationships and temporary state.</summary>
    /// <exception cref="InvalidDataException">The character does not exist.</exception>
    public async Task<int> ShowAsync(
        string projectId,
        string characterId,
        TextWriter output,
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
                state => $"{state.EpisodeId}\t"
                    + (state.SceneNumber is int scene ? $"scene {scene}" : "whole episode")
                    + $"\tclothing: {state.Clothing.Count.ToString(CultureInfo.InvariantCulture)}, "
                    + $"injuries: {state.Injuries.Count.ToString(CultureInfo.InvariantCulture)}, "
                    + $"knowledge: "
                    + state.TemporaryKnowledge.Count.ToString(CultureInfo.InvariantCulture))
            .ConfigureAwait(false);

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

    private static Character Require(StoryBible bible, string projectId, string characterId) =>
        bible.FindCharacter(characterId)
        ?? throw new InvalidDataException(
            $"Character '{characterId}' does not exist in project '{projectId}'.");

    /// <summary>An option holding only blank values clears the list.</summary>
    private static IReadOnlyList<string> ClearIfBlank(IReadOnlyList<string> supplied) =>
        supplied.All(string.IsNullOrWhiteSpace) ? Array.Empty<string>() : supplied;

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
