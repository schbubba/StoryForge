using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App.Storage.Projects;

/// <summary>One unusable part of a stored project.</summary>
public sealed record ProjectValidationIssue(string Path, string Message);

/// <summary>Validated rows and every problem found in a stored project.</summary>
public sealed record ProjectValidationSnapshot(
    IReadOnlyList<Series> Series,
    IReadOnlyList<Season> Seasons,
    IReadOnlyList<Episode> Episodes,
    IReadOnlyList<Character> Characters,
    IReadOnlyList<Location> Locations,
    IReadOnlyList<CanonFact> CanonFacts,
    IReadOnlyList<ProjectValidationIssue> Issues);

/// <summary>
/// Tolerant project reads for <c>validate --project</c>. Unlike the strict
/// readers, a bad row is recorded as an issue and the remaining rows are still
/// checked, so one run can report every broken field by path.
/// </summary>
public sealed partial class ProjectDatabase
{
    /// <summary>
    /// Reads every project, hierarchy and story-bible row for validation,
    /// accumulating one issue per bad field. Requires the current schema.
    /// </summary>
    public async Task<ProjectValidationSnapshot> ReadForValidationAsync(
        SqliteConnection connection,
        Project project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(project);

        var issues = new List<ProjectValidationIssue>();
        var series = await ReadSeriesForValidationAsync(
            connection, issues, cancellationToken).ConfigureAwait(false);
        var seasons = await ReadSeasonsForValidationAsync(
            connection, issues, cancellationToken).ConfigureAwait(false);
        var episodes = await ReadEpisodesForValidationAsync(
            connection, issues, cancellationToken).ConfigureAwait(false);
        CheckHierarchyReferences(series, seasons, episodes, issues);

        var characters = new List<Character>();
        var locations = new List<Location>();
        var facts = new List<CanonFact>();
        var bibleVersion = await ReadBibleVersionForValidationAsync(
            connection, issues, cancellationToken).ConfigureAwait(false);
        if (bibleVersion == StoryBible.CurrentSchemaVersion)
        {
            var relationships = await ReadRelationshipsForValidationAsync(
                connection, issues, cancellationToken).ConfigureAwait(false);
            var states = await ReadStatesForValidationAsync(
                connection, issues, cancellationToken).ConfigureAwait(false);
            var characterRows = await ReadCharactersForValidationAsync(
                connection, relationships, states, issues, cancellationToken)
                .ConfigureAwait(false);
            characters = characterRows.Characters;
            CheckRelationshipTargets(relationships, characterRows.KnownIds, issues);
            CheckStateEpisodes(states, episodes, issues);

            var changes = await ReadChangesForValidationAsync(
                connection, issues, cancellationToken).ConfigureAwait(false);
            CheckLocationChangeEpisodes(changes, episodes, issues);
            locations = await ReadLocationsForValidationAsync(
                connection, changes, issues, cancellationToken).ConfigureAwait(false);
            CheckLocationCharacters(locations, characterRows.KnownIds, issues);

            facts = await ReadCanonFactsForValidationAsync(
                connection, issues, cancellationToken).ConfigureAwait(false);
            CheckCanonLinks(facts, issues);
        }

        return new ProjectValidationSnapshot(
            series, seasons, episodes, characters, locations, facts, issues);
    }

    private async Task<List<Series>> ReadSeriesForValidationAsync(
        SqliteConnection connection,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var series = new List<Series>();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, created_at, position FROM series ORDER BY position, id;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var id = RowText(reader, 0) ?? $"row-{index}";
            try
            {
                series.Add(Series.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    ReadTimestamp(reader, 2),
                    reader.GetInt32(3)));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue($"project.db/hierarchy/series/{id}", exception));
            }
        }

        return series;
    }

    private async Task<List<Season>> ReadSeasonsForValidationAsync(
        SqliteConnection connection,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var seasons = new List<Season>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, series_id, title, created_at, position
            FROM seasons
            ORDER BY position, id;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var id = RowText(reader, 0) ?? $"row-{index}";
            try
            {
                seasons.Add(Season.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    ReadTimestamp(reader, 3),
                    reader.GetInt32(4)));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue($"project.db/hierarchy/seasons/{id}", exception));
            }
        }

        return seasons;
    }

    private async Task<List<Episode>> ReadEpisodesForValidationAsync(
        SqliteConnection connection,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var episodes = new List<Episode>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, series_id, season_id, title, created_at, position
            FROM episodes
            ORDER BY position, id;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var id = RowText(reader, 0) ?? $"row-{index}";
            try
            {
                episodes.Add(Episode.Create(
                    reader.GetString(0),
                    reader.GetString(3),
                    NullableString(reader, 1),
                    NullableString(reader, 2),
                    ReadTimestamp(reader, 4),
                    reader.GetInt32(5)));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue($"project.db/hierarchy/episodes/{id}", exception));
            }
        }

        return episodes;
    }

    private static void CheckHierarchyReferences(
        IReadOnlyList<Series> series,
        IReadOnlyList<Season> seasons,
        IReadOnlyList<Episode> episodes,
        List<ProjectValidationIssue> issues)
    {
        var seriesIds = series.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var season in seasons)
        {
            if (!seriesIds.Contains(season.SeriesId))
            {
                issues.Add(new ProjectValidationIssue(
                    $"project.db/hierarchy/seasons/{season.Id}/series_id",
                    $"references missing series '{season.SeriesId}'."));
            }
        }

        var seasonSeries = seasons.ToDictionary(
            season => season.Id, season => season.SeriesId, StringComparer.Ordinal);
        foreach (var episode in episodes)
        {
            if (episode.SeriesId is not null && !seriesIds.Contains(episode.SeriesId))
            {
                issues.Add(new ProjectValidationIssue(
                    $"project.db/hierarchy/episodes/{episode.Id}/series_id",
                    $"references missing series '{episode.SeriesId}'."));
            }

            if (episode.SeasonId is null)
            {
                continue;
            }

            if (!seasonSeries.TryGetValue(episode.SeasonId, out var seasonSeriesId))
            {
                issues.Add(new ProjectValidationIssue(
                    $"project.db/hierarchy/episodes/{episode.Id}/season_id",
                    $"references missing season '{episode.SeasonId}'."));
            }
            else if (!string.Equals(
                seasonSeriesId, episode.SeriesId, StringComparison.Ordinal))
            {
                issues.Add(new ProjectValidationIssue(
                    $"project.db/hierarchy/episodes/{episode.Id}/series_id",
                    $"season '{episode.SeasonId}' belongs to series "
                    + $"'{seasonSeriesId}', not '{episode.SeriesId}'."));
            }
        }
    }

    private async Task<int> ReadBibleVersionForValidationAsync(
        SqliteConnection connection,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        int version;
        try
        {
            version = await ReadStoryBibleSchemaVersionAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsRowFailure(exception))
        {
            issues.Add(new ProjectValidationIssue(
                "project.db/story-bible/schema", CleanRowMessage(exception)));
            return -1;
        }

        if (version != StoryBible.CurrentSchemaVersion)
        {
            issues.Add(new ProjectValidationIssue(
                "project.db/story-bible/schema",
                $"uses story-bible schema {version}, but this build supports "
                + $"{StoryBible.CurrentSchemaVersion}; upgrade StoryForge."));
        }

        return version;
    }

    private async Task<Dictionary<string, List<CharacterRelationship>>>
        ReadRelationshipsForValidationAsync(
            SqliteConnection connection,
            List<ProjectValidationIssue> issues,
            CancellationToken cancellationToken)
    {
        var relationships = new Dictionary<string, List<CharacterRelationship>>(
            StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT character_id, target_character_id, kind, description
            FROM character_relationships
            ORDER BY character_id, position;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var characterId = RowText(reader, 0) ?? $"row-{index}";
            var targetId = RowText(reader, 1) ?? "row";
            try
            {
                AddRelationship(
                    relationships,
                    reader.GetString(0),
                    CharacterRelationship.Create(
                        reader.GetString(1),
                        reader.GetString(2),
                        NullableString(reader, 3)));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue(
                    $"project.db/story-bible/characters/{characterId}"
                    + $"/relationships/{targetId}",
                    exception));
            }
        }

        return relationships;
    }

    private async Task<Dictionary<string, List<CharacterState>>> ReadStatesForValidationAsync(
        SqliteConnection connection,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var states = new Dictionary<string, List<CharacterState>>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT character_id, episode_id, scene_number,
                   clothing, injuries, temporary_knowledge
            FROM character_states
            ORDER BY character_id, position;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var characterId = RowText(reader, 0) ?? $"row-{index}";
            var episodeId = RowText(reader, 1) ?? "row";
            var sceneNumber = RowInt(reader, 2);
            var path = StatePath(characterId, episodeId, sceneNumber);
            var clothing = ReadListForValidation(
                reader, 3, $"{path}/clothing", issues);
            var injuries = ReadListForValidation(
                reader, 4, $"{path}/injuries", issues);
            var temporaryKnowledge = ReadListForValidation(
                reader, 5, $"{path}/temporary_knowledge", issues);
            try
            {
                AddState(
                    states,
                    reader.GetString(0),
                    CharacterState.Create(
                        reader.GetString(1),
                        sceneNumber,
                        clothing,
                        injuries,
                        temporaryKnowledge));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue(path, exception));
            }
        }

        return states;
    }

    private async Task<(List<Character> Characters, HashSet<string> KnownIds)>
        ReadCharactersForValidationAsync(
            SqliteConnection connection,
            Dictionary<string, List<CharacterRelationship>> relationships,
            Dictionary<string, List<CharacterState>> states,
            List<ProjectValidationIssue> issues,
            CancellationToken cancellationToken)
    {
        var characters = new List<Character>();
        var knownIds = new HashSet<string>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, appearance, voice, personality, background,
                   motivations, knowledge, created_at
            FROM characters
            ORDER BY position;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var rawId = RowText(reader, 0);
            var id = rawId ?? $"row-{index}";
            if (!string.IsNullOrEmpty(rawId))
            {
                knownIds.Add(rawId);
            }

            var path = $"project.db/story-bible/characters/{id}";
            var motivations = ReadListForValidation(
                reader, 6, $"{path}/motivations", issues);
            var knowledge = ReadListForValidation(
                reader, 7, $"{path}/knowledge", issues);
            try
            {
                characters.Add(Character.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    ReadTimestamp(reader, 8),
                    NullableString(reader, 2),
                    NullableString(reader, 3),
                    NullableString(reader, 4),
                    NullableString(reader, 5),
                    motivations,
                    knowledge,
                    relationships.GetValueOrDefault(reader.GetString(0)),
                    states.GetValueOrDefault(reader.GetString(0))));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue(path, exception));
            }
        }

        return (characters, knownIds);
    }

    private static void CheckRelationshipTargets(
        Dictionary<string, List<CharacterRelationship>> relationships,
        HashSet<string> characterIds,
        List<ProjectValidationIssue> issues)
    {
        foreach (var (characterId, items) in relationships)
        {
            foreach (var relationship in items)
            {
                if (!characterIds.Contains(relationship.TargetCharacterId))
                {
                    issues.Add(new ProjectValidationIssue(
                        $"project.db/story-bible/characters/{characterId}"
                        + $"/relationships/{relationship.TargetCharacterId}"
                        + "/target_character_id",
                        $"references missing character "
                        + $"'{relationship.TargetCharacterId}'."));
                }
            }
        }
    }

    private static void CheckStateEpisodes(
        Dictionary<string, List<CharacterState>> states,
        IReadOnlyList<Episode> episodes,
        List<ProjectValidationIssue> issues)
    {
        var episodeIds = episodes
            .Select(episode => episode.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (characterId, items) in states)
        {
            foreach (var state in items)
            {
                if (episodeIds.Contains(state.EpisodeId))
                {
                    continue;
                }

                var scene = state.SceneNumber is int sceneNumber
                    ? $" scene {sceneNumber}"
                    : string.Empty;
                issues.Add(new ProjectValidationIssue(
                    StatePath(characterId, state.EpisodeId, state.SceneNumber),
                    $"Character state references episode '{state.EpisodeId}'{scene}, "
                    + "which is not in the project hierarchy."));
            }
        }
    }

    private static void CheckLocationChangeEpisodes(
        Dictionary<string, List<LocationChange>> changes,
        IReadOnlyList<Episode> episodes,
        List<ProjectValidationIssue> issues)
    {
        var episodeIds = episodes
            .Select(episode => episode.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (locationId, items) in changes)
        {
            for (var index = 0; index < items.Count; index++)
            {
                var change = items[index];
                if (change.EpisodeId is null || episodeIds.Contains(change.EpisodeId))
                {
                    continue;
                }

                issues.Add(new ProjectValidationIssue(
                    $"project.db/story-bible/locations/{locationId}/changes/"
                    + $"{(index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                    $"Location change references episode '{change.EpisodeId}', "
                    + "which is not in the project hierarchy."));
            }
        }
    }

    private async Task<Dictionary<string, List<LocationChange>>>
        ReadChangesForValidationAsync(
            SqliteConnection connection,
            List<ProjectValidationIssue> issues,
            CancellationToken cancellationToken)
    {
        var changes = new Dictionary<string, List<LocationChange>>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT location_id, position, changed_at, summary, episode_id
            FROM location_changes
            ORDER BY location_id, position;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var locationId = RowText(reader, 0) ?? "row";
            var position = RowInt(reader, 1);
            try
            {
                AddChange(
                    changes,
                    reader.GetString(0),
                    LocationChange.Create(
                        ReadTimestamp(reader, 2),
                        reader.GetString(3),
                        RowText(reader, 4)));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue(
                    $"project.db/story-bible/locations/{locationId}"
                    + $"/changes/{position?.ToString() ?? "row"}",
                    exception));
            }
        }

        return changes;
    }

    private async Task<List<Location>> ReadLocationsForValidationAsync(
        SqliteConnection connection,
        Dictionary<string, List<LocationChange>> changes,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var locations = new List<Location>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, description, layout, atmosphere,
                   props, conditions, character_ids, created_at
            FROM locations
            ORDER BY position;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var id = RowText(reader, 0) ?? $"row-{index}";
            var path = $"project.db/story-bible/locations/{id}";
            var props = ReadListForValidation(reader, 5, $"{path}/props", issues);
            var conditions = ReadListForValidation(
                reader, 6, $"{path}/conditions", issues);
            var characterIds = ReadListForValidation(
                reader, 7, $"{path}/character_ids", issues);
            try
            {
                locations.Add(Location.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    ReadTimestamp(reader, 8),
                    NullableString(reader, 2),
                    NullableString(reader, 3),
                    NullableString(reader, 4),
                    props,
                    conditions,
                    characterIds,
                    changes.GetValueOrDefault(reader.GetString(0))));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue(path, exception));
            }
        }

        return locations;
    }

    private static void CheckLocationCharacters(
        IReadOnlyList<Location> locations,
        HashSet<string> characterIds,
        List<ProjectValidationIssue> issues)
    {
        foreach (var location in locations)
        {
            foreach (var characterId in location.CharacterIds)
            {
                if (!characterIds.Contains(characterId))
                {
                    issues.Add(new ProjectValidationIssue(
                        $"project.db/story-bible/locations/{location.Id}"
                        + $"/character_ids/{characterId}",
                        $"references missing character '{characterId}'."));
                }
            }
        }
    }

    private async Task<List<CanonFact>> ReadCanonFactsForValidationAsync(
        SqliteConnection connection,
        List<ProjectValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var facts = new List<CanonFact>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, statement, subject, source, status,
                   supersedes_id, created_at, decided_at, decision_note
            FROM canon_facts
            ORDER BY position;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        var index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            index++;
            var id = RowText(reader, 0) ?? $"row-{index}";
            var path = $"project.db/story-bible/canon-facts/{id}";
            CanonFactStatus? status = null;
            try
            {
                status = ParseCanonStatus(reader.GetString(4));
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue($"{path}/status", exception));
            }

            try
            {
                var fact = CanonFact.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    ReadTimestamp(reader, 6),
                    NullableString(reader, 5));
                if (status is not null && status != CanonFactStatus.Proposed)
                {
                    if (reader.IsDBNull(7))
                    {
                        issues.Add(new ProjectValidationIssue(
                            $"{path}/decided_at",
                            $"is {status.ToString()!.ToLowerInvariant()} but has no "
                            + "decision time."));
                        continue;
                    }

                    fact = fact.Decide(
                        status.Value,
                        ReadTimestamp(reader, 7),
                        NullableString(reader, 8));
                }

                facts.Add(fact);
            }
            catch (Exception exception) when (IsRowFailure(exception))
            {
                issues.Add(RowIssue(path, exception));
            }
        }

        return facts;
    }

    private static void CheckCanonLinks(
        IReadOnlyList<CanonFact> facts,
        List<ProjectValidationIssue> issues)
    {
        var factsById = facts.ToDictionary(fact => fact.Id, StringComparer.Ordinal);
        var approvedSuccessors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fact in facts)
        {
            if (!fact.IsApproved || fact.SupersedesId is null)
            {
                continue;
            }

            if (approvedSuccessors.TryGetValue(fact.SupersedesId, out var existing))
            {
                issues.Add(new ProjectValidationIssue(
                    $"project.db/story-bible/canon-facts/{fact.SupersedesId}/supersedes_id",
                    $"is superseded by approved facts '{existing}' and '{fact.Id}'; only "
                    + "one approved fact may supersede it."));
                continue;
            }

            approvedSuccessors[fact.SupersedesId] = fact.Id;
        }

        foreach (var fact in facts)
        {
            if (fact.SupersedesId is null)
            {
                continue;
            }

            var path = $"project.db/story-bible/canon-facts/{fact.Id}/supersedes_id";
            if (string.Equals(fact.SupersedesId, fact.Id, StringComparison.Ordinal))
            {
                issues.Add(new ProjectValidationIssue(path, "cannot supersede itself."));
                continue;
            }

            if (!factsById.ContainsKey(fact.SupersedesId))
            {
                issues.Add(new ProjectValidationIssue(
                    path,
                    $"references missing canon fact '{fact.SupersedesId}'."));
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = fact;
            while (current.SupersedesId is not null)
            {
                if (!seen.Add(current.Id))
                {
                    issues.Add(new ProjectValidationIssue(
                        path,
                        $"forms a supersede cycle at '{current.Id}'."));
                    break;
                }

                if (!factsById.TryGetValue(current.SupersedesId, out var next))
                {
                    break;
                }

                current = next;
            }
        }
    }

    private static IReadOnlyList<string> ReadListForValidation(
        SqliteDataReader reader,
        int ordinal,
        string path,
        List<ProjectValidationIssue> issues)
    {
        try
        {
            return ReadStringList(reader.GetString(ordinal));
        }
        catch (Exception exception) when (IsRowFailure(exception))
        {
            issues.Add(new ProjectValidationIssue(path, CleanRowMessage(exception)));
            return Array.Empty<string>();
        }
    }

    private static void AddRelationship(
        Dictionary<string, List<CharacterRelationship>> relationships,
        string characterId,
        CharacterRelationship relationship)
    {
        if (!relationships.TryGetValue(characterId, out var items))
        {
            items = new List<CharacterRelationship>();
            relationships[characterId] = items;
        }

        items.Add(relationship);
    }

    private static void AddState(
        Dictionary<string, List<CharacterState>> states,
        string characterId,
        CharacterState state)
    {
        if (!states.TryGetValue(characterId, out var items))
        {
            items = new List<CharacterState>();
            states[characterId] = items;
        }

        items.Add(state);
    }

    private static void AddChange(
        Dictionary<string, List<LocationChange>> changes,
        string locationId,
        LocationChange change)
    {
        if (!changes.TryGetValue(locationId, out var items))
        {
            items = new List<LocationChange>();
            changes[locationId] = items;
        }

        items.Add(change);
    }

    private static string StatePath(string characterId, string episodeId, int? sceneNumber) =>
        $"project.db/story-bible/characters/{characterId}/states/{episodeId}"
        + (sceneNumber is int scene ? $"/scene-{scene}" : string.Empty);

    private static string? RowText(SqliteDataReader reader, int ordinal)
    {
        try
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }
        catch (InvalidCastException)
        {
            return null;
        }
    }

    private static int? RowInt(SqliteDataReader reader, int ordinal)
    {
        try
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
        }
        catch (Exception exception) when (
            exception is InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static bool IsRowFailure(Exception exception) =>
        exception is ArgumentException or FormatException or OverflowException
            or InvalidCastException or InvalidDataException or JsonException;

    private static ProjectValidationIssue RowIssue(string path, Exception exception)
    {
        var argument = exception as ArgumentException;
        var suffix = argument?.ParamName is { Length: > 0 } parameter
            ? $"/{parameter}"
            : string.Empty;
        return new ProjectValidationIssue(path + suffix, CleanRowMessage(exception));
    }

    private static string CleanRowMessage(Exception exception)
    {
        var message = Regex.Replace(
            exception.Message,
            "^Project database '[^']*' ",
            string.Empty);
        var parameter = message.IndexOf("(Parameter", StringComparison.Ordinal);
        if (parameter >= 0)
        {
            message = message[..parameter];
        }

        return message.ReplaceLineEndings(" ").Trim();
    }
}
