using System.Text;
using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// A deterministic, scene-addressable plan derived from an approved outline.
/// </summary>
public sealed record EpisodeScenePlan(
    IReadOnlyList<EpisodeScenePlanEntry> Scenes,
    string OutlineHash,
    IReadOnlyList<string> Continuity,
    int? TargetWords)
{
    /// <summary>Renders the plan as the Markdown stored beside the JSON.</summary>
    public string RenderMarkdown()
    {
        var text = new StringBuilder()
            .Append("# Scene plan\n\n")
            .Append("Outline hash: ").Append(OutlineHash).Append('\n');

        if (TargetWords is int target)
        {
            text.Append("Target words: ").Append(target).Append('\n');
        }

        if (Continuity.Count > 0)
        {
            text.Append("\nEpisode continuity:\n");
            foreach (var item in Continuity)
            {
                text.Append("- ").Append(item).Append('\n');
            }
        }

        foreach (var scene in Scenes)
        {
            text.Append("\n## ").Append(scene.Id).Append(": ")
                .Append(scene.Objective).Append("\n\n");
            text.Append("Location: ")
                .Append(scene.LocationId ?? "none").Append('\n');
            text.Append("Characters: ")
                .AppendJoin(", ", scene.CharacterIds).Append("\n");
            if (scene.Props.Count > 0)
            {
                text.Append("Props: ").AppendJoin(", ", scene.Props).Append('\n');
            }

            text.Append('\n');
            text.Append("Beats:\n");
            foreach (var beat in scene.Beats)
            {
                text.Append("- ").Append(beat).Append('\n');
            }

            if (scene.Continuity.Count > 0)
            {
                text.Append("\nContinuity:\n");
                foreach (var item in scene.Continuity)
                {
                    text.Append("- ").Append(item).Append('\n');
                }
            }

            if (scene.TargetWords is int sceneTarget)
            {
                text.Append("\nTarget words: ").Append(sceneTarget).Append('\n');
            }
        }

        return text.ToString().TrimEnd() + "\n";
    }
}

/// <summary>One ordered scene in a scene plan.</summary>
public sealed record EpisodeScenePlanEntry(
    string Id,
    int Number,
    string? LocationId,
    IReadOnlyList<string> CharacterIds,
    IReadOnlyList<string> Props,
    string Objective,
    IReadOnlyList<string> Beats,
    IReadOnlyList<string> Continuity,
    int? TargetWords);

/// <summary>Builds and validates a scene plan from an approved outline.</summary>
public static class EpisodeScenePlanBuilder
{
    /// <summary>
    /// Derives an ordered plan from the outline. Scene ids are preserved, so a
    /// regenerated plan is addressable without rewriting the outline.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The outline has no scenes, a scene has more than one location, or a scene
    /// references an unavailable character or location.
    /// </exception>
    public static EpisodeScenePlan Create(
        EpisodeOutline outline,
        EpisodeBrief brief,
        IReadOnlySet<string>? characterIds = null,
        IReadOnlySet<string>? locationIds = null,
        IReadOnlySet<string>? propIds = null)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(brief);
        EpisodeOutlineValidator.ValidateStructure(outline);

        var sourceScenes = outline.Scenes;
        if (sourceScenes.Count == 0)
        {
            throw new InvalidDataException("The approved outline has no scenes.");
        }

        var targetWords = brief.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);
        var targetPerScene = targetWords is int target
            ? Math.Max(1, (int)Math.Ceiling(target / (double)sourceScenes.Count))
            : (int?)null;

        EpisodeOutlineValidator.ValidateReferences(
            outline,
            characterIds,
            locationIds,
            propIds);

        var scenes = new List<EpisodeScenePlanEntry>(sourceScenes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var number = 0;

        foreach (var source in sourceScenes)
        {
            number++;
            if (!seen.Add(source.Id))
            {
                throw new InvalidDataException(
                    $"The approved outline repeats scene id '{source.Id}'.");
            }

            if (source.LocationIds.Count > 1)
            {
                throw new InvalidDataException(
                    $"Outline scene '{source.Id}' names more than one location.");
            }

            scenes.Add(new EpisodeScenePlanEntry(
                source.Id,
                number,
                source.LocationIds.Count == 0 ? null : source.LocationIds[0],
                source.CharacterIds,
                source.Props,
                source.Objective,
                source.Beats,
                source.Continuity,
                targetPerScene));
        }

        return new EpisodeScenePlan(
            scenes,
            ArtifactContentHash.OfText(outline.RenderMarkdown()),
            outline.Continuity,
            targetWords);
    }
}
