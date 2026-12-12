using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App;

/// <summary>
/// The location fields the console can set. A null member was not supplied;
/// an empty text value or an all-blank list clears the stored value.
/// </summary>
public sealed record LocationEdit(
    string? Name = null,
    string? Description = null,
    string? Layout = null,
    string? Atmosphere = null,
    IReadOnlyList<string>? Props = null,
    IReadOnlyList<string>? Conditions = null,
    IReadOnlyList<string>? CharacterIds = null);

/// <summary>
/// Creates, lists, shows, updates and deletes story-bible locations and records
/// changes to them. Every write loads the bible for writing so an older project
/// migrates first, and saves it through
/// <see cref="SqliteProjectStore.SaveStoryBibleAsync"/>.
/// </summary>
public sealed class ProjectLocationCommand
{
    private readonly SqliteProjectStore _store;
    private readonly TimeProvider _clock;

    public ProjectLocationCommand(SqliteProjectStore store, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);

        _store = store;
        _clock = clock;
    }

    /// <summary>Appends a location to the project story bible.</summary>
    /// <exception cref="InvalidDataException">
    /// The project or a location field is unusable, the id already exists, or a
    /// named character is missing.
    /// </exception>
    public async Task<int> CreateAsync(
        string projectId,
        string locationId,
        LocationEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        if (bible.FindLocation(locationId) is not null)
        {
            throw new InvalidDataException(
                $"Location '{locationId}' already exists in project '{projectId}'.");
        }

        var characterIds = edit.CharacterIds is null
            ? null
            : RequireCharacters(bible, projectId, ClearIfBlank(edit.CharacterIds));
        var location = Location.Create(
            locationId,
            edit.Name ?? throw new InvalidDataException("A location name is required."),
            _clock.GetUtcNow(),
            edit.Description,
            edit.Layout,
            edit.Atmosphere,
            edit.Props is null ? null : ClearIfBlank(edit.Props),
            edit.Conditions is null ? null : ClearIfBlank(edit.Conditions),
            characterIds);
        await _store
            .SaveStoryBibleAsync(projectId, bible.WithLocation(location), cancellationToken)
            .ConfigureAwait(false);

        await WriteCreatedAsync(output, projectId, location).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints one row per location, in story-bible order.</summary>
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
                $"count: {bible.Locations.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "id\tname\tprops\tconditions\tcharacters\tchanges")
            .ConfigureAwait(false);

        foreach (var location in bible.Locations)
        {
            await output.WriteLineAsync(
                    $"{location.Id}\t{location.Name}\t"
                    + $"{location.Props.Count.ToString(CultureInfo.InvariantCulture)}\t"
                    + $"{location.Conditions.Count.ToString(CultureInfo.InvariantCulture)}\t"
                    + $"{location.CharacterIds.Count.ToString(CultureInfo.InvariantCulture)}\t"
                    + location.Changes.Count.ToString(CultureInfo.InvariantCulture))
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Prints one location with its lists and change history.</summary>
    /// <exception cref="InvalidDataException">The location does not exist.</exception>
    public async Task<int> ShowAsync(
        string projectId,
        string locationId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var location = Require(bible, projectId, locationId);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"location: {location.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"name: {location.Name}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"created: {location.CreatedAt.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await WriteOptionalAsync(output, "description", location.Description)
            .ConfigureAwait(false);
        await WriteOptionalAsync(output, "layout", location.Layout).ConfigureAwait(false);
        await WriteOptionalAsync(output, "atmosphere", location.Atmosphere)
            .ConfigureAwait(false);
        await WriteListAsync(output, "props", location.Props, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(output, "conditions", location.Conditions, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(output, "characters", location.CharacterIds, entry => entry)
            .ConfigureAwait(false);
        await WriteListAsync(
                output,
                "changes",
                location.Changes,
                change => $"{change.ChangedAt.ToString("O", CultureInfo.InvariantCulture)}"
                    + $"\t{change.Summary}"
                    + (change.EpisodeId is null ? string.Empty : $"\tepisode {change.EpisodeId}"))
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Replaces the supplied fields and keeps every omitted one, including the
    /// change history.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The location does not exist, a location field is unusable, or a named
    /// character is missing.
    /// </exception>
    public async Task<int> UpdateAsync(
        string projectId,
        string locationId,
        LocationEdit edit,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var location = Require(bible, projectId, locationId);
        var characterIds = edit.CharacterIds is null
            ? location.CharacterIds
            : RequireCharacters(bible, projectId, ClearIfBlank(edit.CharacterIds));
        var updated = Location.Create(
            location.Id,
            edit.Name ?? location.Name,
            location.CreatedAt,
            edit.Description ?? location.Description,
            edit.Layout ?? location.Layout,
            edit.Atmosphere ?? location.Atmosphere,
            Merge(edit.Props, location.Props),
            Merge(edit.Conditions, location.Conditions),
            characterIds,
            location.Changes);

        await _store
            .SaveStoryBibleAsync(projectId, bible.WithLocation(updated), cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"location: {updated.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"name: {updated.Name}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Removes the location and its change history.</summary>
    /// <exception cref="InvalidDataException">The location does not exist.</exception>
    public async Task<int> DeleteAsync(
        string projectId,
        string locationId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var location = Require(bible, projectId, locationId);

        await _store
            .SaveStoryBibleAsync(projectId, bible.WithoutLocation(location.Id), cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"removed: {location.Id}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Appends one change to the location's history without touching its
    /// description.
    /// </summary>
    /// <exception cref="InvalidDataException">The location does not exist.</exception>
    public async Task<int> ChangeAsync(
        string projectId,
        string locationId,
        string summary,
        string? episodeId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (episodeId is not null)
        {
            var hierarchy = await _store
                .LoadHierarchyAsync(projectId, cancellationToken)
                .ConfigureAwait(false);
            if (!hierarchy.Episodes.Any(item =>
                string.Equals(item.Id, episodeId, StringComparison.Ordinal)))
            {
                throw new InvalidDataException(
                    $"Episode '{episodeId}' does not exist in project '{projectId}'.");
            }
        }

        var bible = await _store
            .LoadStoryBibleForWritingAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var location = Require(bible, projectId, locationId);
        var change = LocationChange.Create(_clock.GetUtcNow(), summary, episodeId);
        var updated = location.WithChange(change);

        await _store
            .SaveStoryBibleAsync(projectId, bible.WithLocation(updated), cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"location: {updated.Id}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"change: {change.ChangedAt.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"summary: {change.Summary}").ConfigureAwait(false);
        if (change.EpisodeId is not null)
        {
            await output.WriteLineAsync($"episode: {change.EpisodeId}").ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                $"changes: {updated.Changes.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        return 0;
    }

    private static Location Require(StoryBible bible, string projectId, string locationId) =>
        bible.FindLocation(locationId)
        ?? throw new InvalidDataException(
            $"Location '{locationId}' does not exist in project '{projectId}'.");

    private static IReadOnlyList<string> RequireCharacters(
        StoryBible bible,
        string projectId,
        IReadOnlyList<string> characterIds)
    {
        foreach (var characterId in characterIds)
        {
            if (bible.FindCharacter(characterId) is null)
            {
                throw new InvalidDataException(
                    $"Character '{characterId}' does not exist in project '{projectId}'.");
            }
        }

        return characterIds;
    }

    /// <summary>An option holding only blank values clears the list.</summary>
    private static IReadOnlyList<string> ClearIfBlank(IReadOnlyList<string> supplied) =>
        supplied.All(string.IsNullOrWhiteSpace) ? Array.Empty<string>() : supplied;

    private static IReadOnlyList<string> Merge(
        IReadOnlyList<string>? supplied,
        IReadOnlyList<string> current) =>
        supplied is null ? current : ClearIfBlank(supplied);

    private static async Task WriteCreatedAsync(
        TextWriter output,
        string projectId,
        Location location)
    {
        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync($"location: {location.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"name: {location.Name}").ConfigureAwait(false);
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
