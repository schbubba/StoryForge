using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Shots;

/// <summary>An ordered, deterministic shot list derived from one scene plan.</summary>
public sealed record ShotPlan
{
    public required string ScenePlanHash { get; init; }

    public required string StyleBibleHash { get; init; }

    public required IReadOnlyList<Shot> Shots { get; init; }

    /// <summary>Canonical text whose hash identifies this shot-plan version.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("scenePlan\t").Append(ScenePlanHash).Append('\n')
            .Append("styleBible\t").Append(StyleBibleHash).Append('\n');
        foreach (var shot in Shots)
        {
            text.Append('\n').Append(shot.CanonicalText());
        }

        return text.ToString();
    }

    /// <summary>SHA-256 of <see cref="CanonicalText"/>.</summary>
    public string Hash() => ArtifactContentHash.OfText(CanonicalText());

    /// <summary>Renders the plan for a person reading the stored file.</summary>
    public string RenderMarkdown()
    {
        var text = new StringBuilder()
            .Append("# Shot plan\n\n")
            .Append("Scene plan hash: ").Append(ScenePlanHash).Append('\n')
            .Append("Style bible hash: ").Append(StyleBibleHash).Append('\n')
            .Append("Shots: ").Append(
                Shots.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (var shot in Shots)
        {
            text.Append("\n## ").Append(shot.Id).Append('\n')
                .Append("- scene: ").Append(shot.SceneId).Append('\n')
                .Append("- framing: ").Append(shot.Framing).Append('\n')
                .Append("- camera: ").Append(shot.CameraMove).Append('\n')
                .Append("- target seconds: ").Append(
                    shot.TargetSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Append('\n')
                .Append("- characters: ")
                .AppendJoin(", ", shot.CharacterIds).Append('\n')
                .Append("- location: ").Append(shot.LocationId ?? "none").Append('\n')
                .Append("- seed: ").Append(
                    shot.Seed.ToString(CultureInfo.InvariantCulture)).Append('\n')
                .Append("- references: ")
                .AppendJoin(", ", shot.ReferenceImagePaths).Append('\n')
                .Append("- prompt: ").Append(shot.Prompt).Append('\n');
        }

        return text.ToString().TrimEnd() + "\n";
    }
}

/// <summary>
/// Derives a shot list from a scene plan and a style bible. The same inputs
/// always produce the same ids, order, prompts and seeds.
/// </summary>
public static class ShotPlanBuilder
{
    private const int MaxBeatShots = 4;

    private static readonly string[] Framings =
    {
        "medium", "close-up", "over-the-shoulder", "wide",
    };

    private static readonly string[] CameraMoves =
    {
        "static", "pan left", "handheld", "dolly in",
    };

    /// <summary>The hash that identifies a scene plan's content.</summary>
    public static string ScenePlanHash(EpisodeScenePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return ArtifactContentHash.OfText(plan.RenderMarkdown());
    }

    /// <summary>Builds the shot list for every scene in plan order.</summary>
    /// <exception cref="InvalidDataException">
    /// The plan has no scenes, or the style bible is invalid.
    /// </exception>
    public static ShotPlan Create(EpisodeScenePlan plan, ProjectStyleBible style)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(style);
        style.Validate();

        if (plan.Scenes.Count == 0)
        {
            throw new InvalidDataException("The scene plan has no scenes to break into shots.");
        }

        var scenePlanHash = ScenePlanHash(plan);
        var styleHash = style.Hash();
        var shots = new List<Shot>();

        foreach (var scene in plan.Scenes)
        {
            var number = 0;
            shots.Add(NewShot(
                style,
                scene,
                ++number,
                "wide",
                "slow push in",
                4.0,
                scene.Objective,
                styleHash));

            foreach (var beat in scene.Beats.Take(MaxBeatShots))
            {
                var index = number - 1;
                shots.Add(NewShot(
                    style,
                    scene,
                    ++number,
                    Framings[index % Framings.Length],
                    CameraMoves[index % CameraMoves.Length],
                    3.0,
                    beat,
                    styleHash));
            }
        }

        return new ShotPlan
        {
            ScenePlanHash = scenePlanHash,
            StyleBibleHash = styleHash,
            Shots = shots,
        };
    }

    private static Shot NewShot(
        ProjectStyleBible style,
        EpisodeScenePlanEntry scene,
        int number,
        string framing,
        string cameraMove,
        double targetSeconds,
        string beat,
        string styleHash)
    {
        var characterReferences = scene.CharacterIds
            .Select(style.ReferenceFor)
            .Where(reference => reference is not null)
            .Select(reference => reference!)
            .ToArray();
        var prompt = Prompt(style, scene, framing, cameraMove, beat);
        if (characterReferences.Length > 0)
        {
            prompt += " " + string.Join(
                " ",
                characterReferences.Select(reference =>
                    $"Character reference ({reference.CharacterId}): "
                    + $"{reference.Description ?? reference.ImagePath}."));
        }

        return new Shot
        {
            Id = $"shot-{scene.Id}-{number.ToString("00", CultureInfo.InvariantCulture)}",
            SceneId = scene.Id,
            Number = number,
            Framing = framing,
            CameraMove = cameraMove,
            TargetSeconds = targetSeconds,
            CharacterIds = scene.CharacterIds,
            LocationId = scene.LocationId,
            Seed = Seed(scene.Id, number, styleHash),
            Prompt = prompt,
            ReferenceImagePaths = characterReferences
                .Select(reference => reference.ImagePath)
                .ToArray(),
        };
    }

    private static string Prompt(
        ProjectStyleBible style,
        EpisodeScenePlanEntry scene,
        string framing,
        string cameraMove,
        string beat)
    {
        var location = scene.LocationId is null
            ? "the scene location"
            : $"location '{scene.LocationId}'";
        var characters = scene.CharacterIds.Count == 0
            ? "no character is present"
            : $"present characters: {string.Join(", ", scene.CharacterIds)}";

        return $"{framing} shot, {cameraMove}, at {location}; {characters}. "
            + $"{beat} Scene: {scene.Id}. Visual style: {style.VisualStyle}. "
            + $"Palette: {style.Palette}. Era: {style.Era}. "
            + $"Aspect ratio: {style.AspectRatio}.";
    }

    private static long Seed(string sceneId, int number, string styleHash)
    {
        var bytes = SHA256.HashData(
            Encoding.UTF8.GetBytes(
                $"{sceneId}|{number.ToString(CultureInfo.InvariantCulture)}|{styleHash}"));
        return BinaryPrimitives.ReadInt64LittleEndian(bytes) & long.MaxValue;
    }
}
