using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Single owner of outline validity rules. Parsing, loading, reference checks,
/// and scene-plan persistence all use these checks so a hand-edited or stale
/// file cannot bypass the rules applied to model output.
/// </summary>
public static class EpisodeOutlineValidator
{
    /// <summary>
    /// Rejects an incomplete outline: missing text, empty acts or scenes, invalid
    /// or duplicate ids, and null collections. The max scene limit is enforced
    /// only when supplied.
    /// </summary>
    /// <exception cref="InvalidDataException">The outline is structurally invalid.</exception>
    public static void ValidateStructure(EpisodeOutline outline, int? maxScenes = null)
    {
        ArgumentNullException.ThrowIfNull(outline);

        if (string.IsNullOrWhiteSpace(outline.Title))
        {
            throw new InvalidDataException("The outline has no non-empty 'title'.");
        }

        if (string.IsNullOrWhiteSpace(outline.Logline))
        {
            throw new InvalidDataException("The outline has no non-empty 'logline'.");
        }

        if (outline.Acts is null || outline.Acts.Count == 0)
        {
            throw new InvalidDataException("The outline has no acts.");
        }

        if (outline.Continuity is null)
        {
            throw new InvalidDataException("The outline has null continuity.");
        }

        var actIds = new HashSet<string>(StringComparer.Ordinal);
        var sceneIds = new HashSet<string>(StringComparer.Ordinal);
        var sceneCount = 0;

        foreach (var act in outline.Acts)
        {
            if (act is null)
            {
                throw new InvalidDataException("The outline has a null act.");
            }

            ValidateId(act.Id, "act");
            if (!actIds.Add(act.Id))
            {
                throw new InvalidDataException(
                    $"The outline repeats act id '{act.Id}' more than once.");
            }

            if (string.IsNullOrWhiteSpace(act.Summary))
            {
                throw new InvalidDataException(
                    $"Outline act '{act.Id}' has no non-empty summary.");
            }

            if (act.Scenes is null || act.Scenes.Count == 0)
            {
                throw new InvalidDataException(
                    $"Outline act '{act.Id}' has no scenes.");
            }

            foreach (var scene in act.Scenes)
            {
                if (scene is null)
                {
                    throw new InvalidDataException(
                        $"Outline act '{act.Id}' has a null scene.");
                }

                ValidateId(scene.Id, "scene");
                if (!sceneIds.Add(scene.Id))
                {
                    throw new InvalidDataException(
                        $"The outline repeats scene id '{scene.Id}' more than once.");
                }

                if (string.IsNullOrWhiteSpace(scene.Objective))
                {
                    throw new InvalidDataException(
                        $"Outline scene '{scene.Id}' has no non-empty objective.");
                }

                if (scene.Beats is null || scene.Beats.Count == 0)
                {
                    throw new InvalidDataException(
                        $"Outline scene '{scene.Id}' has no beats.");
                }

                if (scene.CharacterIds is null
                    || scene.LocationIds is null
                    || scene.Props is null
                    || scene.Continuity is null)
                {
                    throw new InvalidDataException(
                        $"Outline scene '{scene.Id}' has null collections.");
                }

                sceneCount++;
            }
        }

        if (maxScenes is int max && sceneCount > max)
        {
            throw new InvalidDataException(
                $"The outline has {sceneCount} scenes, more than {max}.");
        }
    }

    /// <summary>
    /// Rejects references to characters, locations, or props that are not in the
    /// supplied allowed sets. A null set means that kind is not constrained.
    /// </summary>
    /// <exception cref="InvalidDataException">A scene names an unknown reference.</exception>
    public static void ValidateReferences(
        EpisodeOutline outline,
        IReadOnlySet<string>? characterIds,
        IReadOnlySet<string>? locationIds,
        IReadOnlySet<string>? propIds = null)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ValidateStructure(outline);

        foreach (var scene in outline.Scenes)
        {
            if (characterIds is not null)
            {
                foreach (var characterId in scene.CharacterIds)
                {
                    if (!characterIds.Contains(characterId))
                    {
                        throw new InvalidDataException(
                            $"Outline scene '{scene.Id}' names unknown character "
                            + $"'{characterId}'.");
                    }
                }
            }

            if (locationIds is not null)
            {
                foreach (var locationId in scene.LocationIds)
                {
                    if (!locationIds.Contains(locationId))
                    {
                        throw new InvalidDataException(
                            $"Outline scene '{scene.Id}' names unknown location "
                            + $"'{locationId}'.");
                    }
                }
            }

            if (propIds is not null)
            {
                foreach (var prop in scene.Props)
                {
                    if (!propIds.Contains(prop))
                    {
                        throw new InvalidDataException(
                            $"Outline scene '{scene.Id}' names unknown prop '{prop}'.");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Checks that a scene plan is exactly the plan derived from this outline.
    /// This stops a caller from persisting an arbitrary plan alongside a valid
    /// outline hash.
    /// </summary>
    /// <exception cref="InvalidDataException">The plan does not match the outline.</exception>
    public static void ValidatePlan(
        EpisodeOutline outline,
        EpisodeScenePlan plan,
        EpisodeBrief? brief = null)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(plan);
        ValidateStructure(outline);

        if (plan.Scenes is null)
        {
            throw new InvalidDataException("The scene plan has no scene collection.");
        }

        var source = outline.Scenes;
        if (plan.Scenes.Count != source.Count)
        {
            throw new InvalidDataException(
                $"The scene plan has {plan.Scenes.Count} scenes but the outline has "
                + $"{source.Count}.");
        }

        for (var index = 0; index < source.Count; index++)
        {
            var expected = source[index];
            var actual = plan.Scenes[index];
            if (actual is null
                || actual.CharacterIds is null
                || actual.Props is null
                || actual.Beats is null
                || actual.Continuity is null
                || actual.Number != index + 1
                || !string.Equals(actual.Id, expected.Id, StringComparison.Ordinal)
                || !string.Equals(
                    actual.Objective, expected.Objective, StringComparison.Ordinal)
                || !string.Equals(
                    actual.LocationId,
                    expected.LocationIds.Count == 0 ? null : expected.LocationIds[0],
                    StringComparison.Ordinal)
                || !actual.CharacterIds.SequenceEqual(expected.CharacterIds)
                || !actual.Props.SequenceEqual(expected.Props)
                || !actual.Beats.SequenceEqual(expected.Beats)
                || !actual.Continuity.SequenceEqual(expected.Continuity))
            {
                throw new InvalidDataException(
                    $"Scene plan entry {index + 1} does not match the outline.");
            }
        }

        var targetWords = brief?.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);
        var expectedPerScene = targetWords is int target
            ? Math.Max(1, (int)Math.Ceiling(target / (double)source.Count))
            : (int?)null;
        if (plan.TargetWords != targetWords
            || plan.Scenes.Any(scene => scene.TargetWords != expectedPerScene))
        {
            throw new InvalidDataException(
                "The scene plan target words do not match the brief.");
        }
    }

    private static void ValidateId(string value, string kind)
    {
        try
        {
            SlugId.Validate(value, "id", $"Outline {kind} id");
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
    }
}
