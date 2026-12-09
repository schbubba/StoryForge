using System.Text;
using System.Text.RegularExpressions;
using StoryForge.Core.Episodes;
using StoryForge.Core.Projects;
using StoryForge.Core.Story;

namespace StoryForge.Core.Context;

/// <summary>
/// Builds one deterministic context bundle for an episode from the brief, the
/// story bible and the project hierarchy.
/// </summary>
/// <remarks>
/// Selection is ordered and idempotent: the brief cast names the required
/// characters, their relationships and locations select supporting characters,
/// and only approved, unsuperseded canon is eligible. Optional context is added
/// in a fixed order (locations, supporting characters, supporting canon, prior
/// events) while the rendered text fits the budget. Required context still in
/// effect is never dropped; if it does not fit, the whole bundle is rejected.
/// </remarks>
public sealed class EpisodeContextAssembler
{
    /// <summary>Default context budget in characters.</summary>
    public const int DefaultMaxCharacters = 6_000;

    /// <summary>Assembles the context for one episode.</summary>
    /// <exception cref="ArgumentException">The episode is not in the hierarchy.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The budget is not positive.</exception>
    /// <exception cref="ContextBudgetExceededException">
    /// The required characters, canon and constraints alone exceed the budget.
    /// </exception>
    public EpisodeContextBundle Assemble(
        EpisodeBrief brief,
        Episode episode,
        ProjectHierarchy hierarchy,
        StoryBible bible,
        int? maxCharacters = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(hierarchy);
        ArgumentNullException.ThrowIfNull(bible);

        var max = maxCharacters ?? DefaultMaxCharacters;
        if (max < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCharacters), max, "The context budget must be positive.");
        }

        if (!hierarchy.Episodes.Any(
            candidate => string.Equals(candidate.Id, episode.Id, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"Episode '{episode.Id}' is not in project '{hierarchy.Project.Id}'.",
                nameof(episode));
        }

        var unresolved = new List<ContextUnresolved>();
        var requiredCharacters = new List<ContextCharacterItem>();
        var requiredIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in brief.Cast)
        {
            var character = bible.Characters.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, member.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.Id, member.Name, StringComparison.OrdinalIgnoreCase));
            if (character is null)
            {
                if (!unresolved.Any(item => string.Equals(
                    item.Id, member.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    unresolved.Add(new ContextUnresolved(
                        "character",
                        member.Name,
                        "named in the brief cast but not in the story bible"));
                }

                continue;
            }

            if (!requiredIds.Add(character.Id))
            {
                continue;
            }

            requiredCharacters.Add(new ContextCharacterItem(
                character,
                EpisodeStates(character, episode.Id),
                "required: named in the brief cast",
                IsRequired: true));
        }

        var locations = bible.Locations
            .Where(location => location.CharacterIds.Any(requiredIds.Contains))
            .Select(location =>
            {
                var names = RequiredNames(location.CharacterIds, requiredCharacters);
                return new ContextLocationItem(
                    location,
                    "tied to required "
                    + (names.Count == 1 ? "character " : "characters ")
                    + string.Join(", ", names));
            })
            .ToArray();
        var supportingCharacters = new List<CharacterCandidate>();
        foreach (var character in bible.Characters)
        {
            if (requiredIds.Contains(character.Id))
            {
                continue;
            }

            var related = requiredCharacters.FirstOrDefault(required =>
                required.Character.Relationships.Any(relationship => string.Equals(
                    relationship.TargetCharacterId, character.Id, StringComparison.Ordinal))
                || character.Relationships.Any(relationship => string.Equals(
                    relationship.TargetCharacterId,
                    required.Character.Id,
                    StringComparison.Ordinal)));
            if (related is not null)
            {
                supportingCharacters.Add(new CharacterCandidate(
                    new ContextCharacterItem(
                        character,
                        EpisodeStates(character, episode.Id),
                        $"supporting: related to {related.Character.Name}",
                        IsRequired: false),
                    IsIndependent: true));
                continue;
            }

            if (character.States.Any(state => string.Equals(
                state.EpisodeId, episode.Id, StringComparison.Ordinal)))
            {
                supportingCharacters.Add(new CharacterCandidate(
                    new ContextCharacterItem(
                        character,
                        EpisodeStates(character, episode.Id),
                        $"supporting: has state for episode {episode.Id}",
                        IsRequired: false),
                    IsIndependent: true));
                continue;
            }

            if (locations.Any(candidate => candidate.Location.CharacterIds.Contains(
                character.Id, StringComparer.Ordinal)))
            {
                supportingCharacters.Add(new CharacterCandidate(
                    new ContextCharacterItem(
                        character,
                        EpisodeStates(character, episode.Id),
                        "supporting: tied to a selected location",
                        IsRequired: false),
                    IsIndependent: false));
            }
        }

        var selectedIds = new HashSet<string>(requiredIds, StringComparer.Ordinal);
        foreach (var candidate in supportingCharacters)
        {
            selectedIds.Add(candidate.Item.Character.Id);
        }

        var knownLocationIds = locations
            .Select(item => item.Location.Id)
            .ToHashSet(StringComparer.Ordinal);
        var supportingLocations = bible.Locations
            .Where(location => !knownLocationIds.Contains(location.Id)
                && location.CharacterIds.Any(selectedIds.Contains))
            .Select(location => new ContextLocationItem(
                location,
                SupportingLocationReason(location, supportingCharacters)))
            .ToArray();
        if (supportingLocations.Length > 0)
        {
            locations = locations.Concat(supportingLocations).ToArray();
        }

        var requiredCanon = new List<ContextCanonItem>();
        var supportingCanon = new List<CanonCandidate>();
        var omissions = new List<ContextOmission>();
        foreach (var fact in bible.CanonFacts)
        {
            if (!fact.IsApproved)
            {
                continue;
            }

            var successor = SupersedingHead(bible, fact);
            var requiredSubject = requiredCharacters.FirstOrDefault(candidate =>
                MatchesSubject(fact, candidate.Character));
            if (requiredSubject is not null)
            {
                if (successor is not null)
                {
                    omissions.Add(new ContextOmission(
                        "canon", fact.Id, $"superseded by {successor.Id}"));
                    continue;
                }

                requiredCanon.Add(new ContextCanonItem(
                    fact,
                    $"required: approved canon for {requiredSubject.Character.Name}",
                    IsRequired: true));
                continue;
            }

            var supportingSubject = supportingCharacters.FirstOrDefault(candidate =>
                MatchesSubject(fact, candidate.Item.Character));
            if (supportingSubject is not null)
            {
                if (successor is not null)
                {
                    omissions.Add(new ContextOmission(
                        "canon", fact.Id, $"superseded by {successor.Id}"));
                    continue;
                }

                supportingCanon.Add(new CanonCandidate(
                    new ContextCanonItem(
                        fact,
                        $"supporting: approved canon for "
                        + $"{supportingSubject.Item.Character.Name}",
                        IsRequired: false),
                    DependencyKind: "character",
                    DependencyId: supportingSubject.Item.Character.Id));
                continue;
            }

            var locationSubject = locations.FirstOrDefault(candidate =>
                MatchesSubject(fact, candidate.Location));
            if (locationSubject is not null)
            {
                if (successor is not null)
                {
                    omissions.Add(new ContextOmission(
                        "canon", fact.Id, $"superseded by {successor.Id}"));
                    continue;
                }

                supportingCanon.Add(new CanonCandidate(
                    new ContextCanonItem(
                        fact,
                        $"supporting: approved canon for {locationSubject.Location.Name}",
                        IsRequired: false),
                    DependencyKind: "location",
                    DependencyId: locationSubject.Location.Id));
                continue;
            }

            if (IsRecordedFrom(fact.Source, episode.Id))
            {
                if (successor is not null)
                {
                    omissions.Add(new ContextOmission(
                        "canon", fact.Id, $"superseded by {successor.Id}"));
                    continue;
                }

                supportingCanon.Add(new CanonCandidate(
                    new ContextCanonItem(
                        fact,
                        $"supporting: approved canon recorded from {episode.Id}",
                        IsRequired: false),
                    DependencyKind: null,
                    DependencyId: null));
            }
        }

        var constraints = brief.Constraints
            .Select(text => new ContextConstraintItem(text, "required: brief constraint"))
            .Concat(brief.BannedTerms.Select(term => new ContextConstraintItem(
                $"Banned term: {term}", "required: brief banned term")))
            .Concat(brief.RequiredMentions.Select(term => new ContextConstraintItem(
                $"Required mention: {term}", "required: brief required mention")))
            .ToList();
        if (brief.MaxScenes is int maxScenes)
        {
            constraints.Add(new ContextConstraintItem(
                $"Maximum scenes: {maxScenes}", "required: brief max scenes"));
        }

        var includedSupporting = new List<ContextCharacterItem>();
        var includedLocations = new List<ContextLocationItem>();
        var includedSupportingCanon = new List<ContextCanonItem>();
        var includedEvents = new List<ContextEventItem>();

        var requiredText = Render(
            episode,
            requiredCharacters,
            includedSupporting,
            includedLocations,
            requiredCanon,
            includedSupportingCanon,
            includedEvents,
            constraints,
            bible);
        if (requiredText.Length > max)
        {
            throw new ContextBudgetExceededException(requiredText.Length, max);
        }

        bool Fits() => Render(
            episode,
            requiredCharacters,
            includedSupporting,
            includedLocations,
            requiredCanon,
            includedSupportingCanon,
            includedEvents,
            constraints,
            bible).Length <= max;

        foreach (var location in locations)
        {
            includedLocations.Add(location);
            if (!Fits())
            {
                includedLocations.RemoveAt(includedLocations.Count - 1);
                omissions.Add(new ContextOmission(
                    "location", location.Location.Id, "prompt budget"));
            }
        }

        var includedLocationIds = includedLocations
            .Select(item => item.Location.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var candidate in supportingCharacters)
        {
            ContextCharacterItem item;
            if (candidate.IsIndependent)
            {
                item = candidate.Item;
            }
            else
            {
                var tiedLocationIds = locations
                    .Where(location => location.Location.CharacterIds.Contains(
                        candidate.Item.Character.Id, StringComparer.Ordinal))
                    .Select(location => location.Location.Id)
                    .ToArray();
                var qualifyingLocation = tiedLocationIds
                    .Select(id => includedLocations.FirstOrDefault(
                        item => string.Equals(item.Location.Id, id, StringComparison.Ordinal)))
                    .FirstOrDefault(item => item is not null);
                if (qualifyingLocation is null)
                {
                    omissions.Add(new ContextOmission(
                        "character",
                        candidate.Item.Character.Id,
                        $"locations {string.Join(", ", tiedLocationIds)} omitted"));
                    continue;
                }

                item = candidate.Item with
                {
                    Reason = $"supporting: tied to location {qualifyingLocation.Location.Name}",
                };
            }

            includedSupporting.Add(item);
            if (!Fits())
            {
                includedSupporting.RemoveAt(includedSupporting.Count - 1);
                omissions.Add(new ContextOmission(
                    "character",
                    candidate.Item.Character.Id,
                    "prompt budget"));
            }
        }

        var includedCharacterIds = requiredCharacters
            .Select(item => item.Character.Id)
            .Concat(includedSupporting.Select(item => item.Character.Id))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var candidate in supportingCanon)
        {
            if (candidate.DependencyKind is not null
                && !DependsOnIncluded(candidate, includedCharacterIds, includedLocationIds))
            {
                omissions.Add(new ContextOmission(
                    "canon",
                    candidate.Item.Fact.Id,
                    $"{candidate.DependencyKind} {candidate.DependencyId} omitted"));
                continue;
            }

            includedSupportingCanon.Add(candidate.Item);
            if (!Fits())
            {
                includedSupportingCanon.RemoveAt(includedSupportingCanon.Count - 1);
                omissions.Add(new ContextOmission(
                    "canon", candidate.Item.Fact.Id, "prompt budget"));
            }
        }

        var episodeOrder = EpisodeOrder(hierarchy);
        foreach (var location in includedLocations)
        {
            foreach (var change in location.Location.Changes)
            {
                if (!IsPriorHistory(change, episode, episodeOrder, out var reason))
                {
                    omissions.Add(new ContextOmission(
                        "event",
                        $"{location.Location.Id}/{change.ChangedAt:O}",
                        reason));
                    continue;
                }

                includedEvents.Add(new ContextEventItem(
                    location.Location.Id,
                    location.Location.Name,
                    change,
                    $"event: history of {location.Location.Name}"));
                if (!Fits())
                {
                    includedEvents.RemoveAt(includedEvents.Count - 1);
                    omissions.Add(new ContextOmission(
                        "event",
                        $"{location.Location.Id}/{change.ChangedAt:O}",
                        "prompt budget"));
                }
            }
        }

        var projectText = Render(
            episode,
            requiredCharacters,
            includedSupporting,
            includedLocations,
            requiredCanon,
            includedSupportingCanon,
            includedEvents,
            Array.Empty<ContextConstraintItem>(),
            bible);
        var text = Render(
            episode,
            requiredCharacters,
            includedSupporting,
            includedLocations,
            requiredCanon,
            includedSupportingCanon,
            includedEvents,
            constraints,
            bible);

        return new EpisodeContextBundle(
            episode,
            requiredCharacters.Concat(includedSupporting).ToArray(),
            includedLocations.ToArray(),
            requiredCanon.Concat(includedSupportingCanon).ToArray(),
            includedEvents.ToArray(),
            constraints,
            omissions,
            unresolved.ToArray(),
            max,
            projectText,
            text);
    }

    private static bool IsRecordedFrom(string source, string episodeId) =>
        string.Equals(source, episodeId, StringComparison.OrdinalIgnoreCase)
        || source.StartsWith(episodeId + ":", StringComparison.OrdinalIgnoreCase);

    private static CanonFact? SupersedingHead(StoryBible bible, CanonFact fact)
    {
        var current = bible.FindSuperseding(fact.Id);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current is not null && seen.Add(current.Id))
        {
            var next = bible.FindSuperseding(current.Id);
            if (next is null)
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private static string SupportingLocationReason(
        Location location,
        IReadOnlyList<CharacterCandidate> characters)
    {
        var names = location.CharacterIds
            .Select(id => characters.FirstOrDefault(candidate => string.Equals(
                candidate.Item.Character.Id, id, StringComparison.Ordinal)))
            .Where(candidate => candidate is not null)
            .Select(candidate => candidate!.Item.Character.Name)
            .ToList();
        return "tied to supporting "
            + (names.Count == 1 ? "character " : "characters ")
            + string.Join(", ", names);
    }

    private static bool DependsOnIncluded(
        CanonCandidate candidate,
        HashSet<string> characterIds,
        HashSet<string> locationIds) =>
        candidate.DependencyKind switch
        {
            "character" => candidate.DependencyId is not null
                && characterIds.Contains(candidate.DependencyId),
            "location" => candidate.DependencyId is not null
                && locationIds.Contains(candidate.DependencyId),
            _ => true,
        };

    private static bool MatchesSubject(CanonFact fact, Character character) =>
        string.Equals(fact.Subject, character.Name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(fact.Subject, character.Id, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSubject(CanonFact fact, Location location) =>
        string.Equals(fact.Subject, location.Name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(fact.Subject, location.Id, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<CharacterState> EpisodeStates(
        Character character,
        string episodeId) =>
        character.States
            .Where(state => string.Equals(
                state.EpisodeId, episodeId, StringComparison.Ordinal))
            .OrderBy(state => state.SceneNumber is null ? 0 : 1)
            .ThenBy(state => state.SceneNumber ?? 0)
            .ToArray();

    private static List<string> RequiredNames(
        IEnumerable<string> characterIds,
        IReadOnlyList<ContextCharacterItem> requiredCharacters) =>
        characterIds
            .Select(id => requiredCharacters.FirstOrDefault(item =>
                string.Equals(item.Character.Id, id, StringComparison.Ordinal)))
            .Where(item => item is not null)
            .Select(item => item!.Character.Name)
            .ToList();

    /// <summary>
    /// Renders only the context relevant to one scene: its characters and location,
    /// all required canon, canon attached to those subjects, and that location's
    /// prior events. Brief constraints remain because they apply to every scene.
    /// </summary>
    public static string RenderSceneContext(
        EpisodeContextBundle context,
        EpisodeScenePlanEntry scene)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(scene);

        var characterIds = scene.CharacterIds.ToHashSet(StringComparer.Ordinal);
        var characters = context.Characters
            .Where(item => item.IsRequired || characterIds.Contains(item.Character.Id))
            .ToArray();
        var locations = scene.LocationId is null
            ? Array.Empty<ContextLocationItem>()
            : context.Locations
                .Where(item => string.Equals(
                    item.Location.Id, scene.LocationId, StringComparison.Ordinal))
                .ToArray();
        var requiredCanon = context.CanonFacts
            .Where(item => item.IsRequired)
            .ToArray();
        var supportingCanon = context.CanonFacts
            .Where(item => !item.IsRequired
                && (characters.Any(character => MatchesSubject(item.Fact, character.Character))
                    || locations.Any(location => MatchesSubject(item.Fact, location.Location))))
            .ToArray();
        var locationIds = locations
            .Select(item => item.Location.Id)
            .ToHashSet(StringComparer.Ordinal);
        var events = context.Events
            .Where(item => locationIds.Contains(item.LocationId))
            .ToArray();

        return Render(
            context.Episode,
            characters,
            Array.Empty<ContextCharacterItem>(),
            locations,
            requiredCanon,
            supportingCanon,
            events,
            context.Constraints,
            bible: null);
    }

    /// <summary>
    /// Orders episodes across series, seasons and standalone scopes so a change
    /// can be placed before or after the episode being assembled. Standalone
    /// episodes sit before series content: they have no series or season to
    /// order them by.
    /// </summary>
    private static Dictionary<string, (int Series, int Season, int Position)> EpisodeOrder(
        ProjectHierarchy hierarchy)
    {
        var seriesPositions = hierarchy.Series.ToDictionary(
            item => item.Id, item => item.Position, StringComparer.Ordinal);
        var seasonPositions = hierarchy.Seasons.ToDictionary(
            item => item.Id, item => item.Position, StringComparer.Ordinal);
        var order = new Dictionary<string, (int, int, int)>(StringComparer.Ordinal);
        foreach (var item in hierarchy.Episodes)
        {
            var series = item.SeriesId is not null
                && seriesPositions.TryGetValue(item.SeriesId, out var seriesPosition)
                    ? seriesPosition
                    : -1;
            var season = item.SeasonId is not null
                && seasonPositions.TryGetValue(item.SeasonId, out var seasonPosition)
                    ? seasonPosition
                    : -1;
            order[item.Id] = (series, season, item.Position);
        }

        return order;
    }

    /// <summary>
    /// Decides whether a recorded location change is prior history for this
    /// episode. A change recorded for a later episode is future plot and must
    /// not reach the prompt; a change with no recorded episode predates
    /// provenance, so it is treated as prior, which is all its data supports.
    /// </summary>
    private static bool IsPriorHistory(
        LocationChange change,
        Episode episode,
        IReadOnlyDictionary<string, (int Series, int Season, int Position)> order,
        out string reason)
    {
        reason = string.Empty;
        if (change.EpisodeId is null
            || string.Equals(change.EpisodeId, episode.Id, StringComparison.Ordinal))
        {
            return true;
        }

        if (!order.TryGetValue(change.EpisodeId, out var recorded))
        {
            reason = $"recorded for episode '{change.EpisodeId}', which is not in the project";
            return false;
        }

        if (recorded.CompareTo(order[episode.Id]) < 0)
        {
            return true;
        }

        reason = $"recorded for later episode '{change.EpisodeId}'";
        return false;
    }

    private static string Render(
        Episode episode,
        IReadOnlyList<ContextCharacterItem> requiredCharacters,
        IReadOnlyList<ContextCharacterItem> supportingCharacters,
        IReadOnlyList<ContextLocationItem> locations,
        IReadOnlyList<ContextCanonItem> requiredCanon,
        IReadOnlyList<ContextCanonItem> supportingCanon,
        IReadOnlyList<ContextEventItem> events,
        IReadOnlyList<ContextConstraintItem> constraints,
        StoryBible? bible = null)
    {
        var text = new StringBuilder()
            .Append("Episode: ").Append(Inline(episode.Id))
            .Append(" (").Append(Inline(episode.Title)).Append(")\n");

        var characters = requiredCharacters.Concat(supportingCharacters).ToArray();
        if (characters.Length > 0)
        {
            text.Append("\nCharacters:\n");
            foreach (var item in characters)
            {
                AppendCharacter(text, item, bible);
            }
        }

        if (locations.Count > 0)
        {
            text.Append("\nLocations:\n");
            foreach (var item in locations)
            {
                AppendLocation(text, item.Location, bible);
            }
        }

        var canon = requiredCanon.Concat(supportingCanon).ToArray();
        if (canon.Length > 0)
        {
            text.Append("\nCanon:\n");
            foreach (var item in canon)
            {
                text.Append("- ").Append(Inline(item.Fact.Id)).Append(": ")
                    .Append(Inline(item.Fact.Statement)).Append('\n')
                    .Append("  subject: ").Append(Inline(item.Fact.Subject)).Append('\n')
                    .Append("  source: ").Append(Inline(item.Fact.Source)).Append('\n');
            }
        }

        if (events.Count > 0)
        {
            text.Append("\nPrior events:\n");
            foreach (var item in events)
            {
                text.Append("- ").Append(Inline(item.LocationName))
                    .Append(" (").Append(Inline(item.LocationId)).Append("): ")
                    .Append(item.Change.ChangedAt.ToString(
                        "O", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(": ").Append(Inline(item.Change.Summary)).Append('\n');
            }
        }

        if (constraints.Count > 0)
        {
            text.Append("\nConstraints:\n");
            foreach (var item in constraints)
            {
                text.Append("- ").Append(Inline(item.Text)).Append('\n');
            }
        }

        return text.ToString();
    }

    private static void AppendCharacter(
        StringBuilder text,
        ContextCharacterItem item,
        StoryBible? bible)
    {
        var character = item.Character;
        text.Append("- ").Append(Inline(character.Name))
            .Append(" (").Append(Inline(character.Id)).Append(")\n");
        AppendField(text, "appearance", character.Appearance);
        AppendField(text, "voice", character.Voice);
        AppendField(text, "personality", character.Personality);
        AppendField(text, "background", character.Background);
        AppendList(text, "motivations", character.Motivations);
        AppendList(text, "knowledge", character.Knowledge);
        foreach (var relationship in character.Relationships)
        {
            var target = bible?.FindCharacter(relationship.TargetCharacterId);
            text.Append("  relationship: ")
                .Append(Inline(target?.Name ?? relationship.TargetCharacterId))
                .Append(" (").Append(Inline(relationship.Kind)).Append(')');
            if (relationship.Description is not null)
            {
                text.Append(": ").Append(Inline(relationship.Description));
            }

            text.Append('\n');
        }

        foreach (var state in item.States)
        {
            text.Append("  state: ")
                .Append(state.SceneNumber is int scene
                    ? $"scene {scene}"
                    : "whole episode")
                .Append('\n');
            AppendField(text, "clothing", state.Clothing, indent: "    ", separator: "; ");
            AppendField(text, "injuries", state.Injuries, indent: "    ", separator: "; ");
            AppendField(
                text,
                "temporary knowledge",
                state.TemporaryKnowledge,
                indent: "    ",
                separator: "; ");
        }
    }

    private static void AppendLocation(
        StringBuilder text,
        Location location,
        StoryBible? bible)
    {
        text.Append("- ").Append(Inline(location.Name))
            .Append(" (").Append(Inline(location.Id)).Append(")\n");
        AppendField(text, "description", location.Description);
        AppendField(text, "layout", location.Layout);
        AppendField(text, "atmosphere", location.Atmosphere);
        AppendList(text, "props", location.Props);
        AppendList(text, "conditions", location.Conditions);
        var characters = location.CharacterIds
            .Select(id => Inline(bible?.FindCharacter(id)?.Name ?? id))
            .ToArray();
        if (characters.Length > 0)
        {
            text.Append("  characters: ").AppendJoin(", ", characters).Append('\n');
        }
    }

    private static void AppendField(
        StringBuilder text,
        string label,
        string? value,
        string indent = "  ")
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.Append(indent).Append(label).Append(": ").Append(Inline(value)).Append('\n');
        }
    }

    private static void AppendField(
        StringBuilder text,
        string label,
        IReadOnlyList<string> values,
        string indent,
        string separator)
    {
        if (values.Count > 0)
        {
            text.Append(indent).Append(label).Append(": ")
                .AppendJoin(separator, values.Select(Inline)).Append('\n');
        }
    }

    private static void AppendList(
        StringBuilder text,
        string label,
        IReadOnlyList<string> values)
    {
        if (values.Count > 0)
        {
            text.Append("  ").Append(label).Append(": ")
                .AppendJoin("; ", values.Select(Inline)).Append('\n');
        }
    }

    private static readonly Regex InlinePattern = new(
        @"(?:[\u0000-\u001F\u007F-\u009F]|[^\S ])+",
        RegexOptions.Compiled);

    /// <summary>
    /// Renders one stored value on a single line. The context is a line-oriented
    /// prompt, so a line break or control character in a stored field would forge
    /// a section the assembler never produced. Stored text keeps its form; only
    /// the rendered prompt is flattened.
    /// </summary>
    private static string Inline(string value) =>
        InlinePattern.Replace(value, " ").Trim();

    private sealed record CharacterCandidate(
        ContextCharacterItem Item,
        bool IsIndependent);

    private sealed record CanonCandidate(
        ContextCanonItem Item,
        string? DependencyKind,
        string? DependencyId);
}
