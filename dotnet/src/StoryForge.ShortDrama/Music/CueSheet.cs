using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Music;

/// <summary>
/// One music cue placed inside a scene. Timing is absolute from the start of
/// the episode, so a renderer can mix the cue without re-deriving the plan.
/// </summary>
public sealed record MusicCue
{
    public required string Id { get; init; }

    public required string SceneId { get; init; }

    /// <summary>Mood the engine is asked to score, such as tense or hopeful.</summary>
    public required string Mood { get; init; }

    /// <summary>Start offset from the episode start, in seconds.</summary>
    public required double StartSeconds { get; init; }

    /// <summary>Cue length, always inside the scene it targets.</summary>
    public required double DurationSeconds { get; init; }

    /// <summary>Level the cue is normalized to before ducking.</summary>
    public required double TargetLevelDbfs { get; init; }

    /// <summary>How far the cue ducks under dialogue, in dB.</summary>
    public required double DuckingDb { get; init; }

    /// <summary>Stable generation seed derived from the scene and scene plan.</summary>
    public required long Seed { get; init; }

    /// <summary>Canonical text whose hash identifies this cue.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("id\t").Append(Id).Append('\n')
            .Append("scene\t").Append(SceneId).Append('\n')
            .Append("mood\t").Append(Mood).Append('\n')
            .Append("start\t").Append(
                StartSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("duration\t").Append(
                DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("level\t").Append(
                TargetLevelDbfs.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("ducking\t").Append(
                DuckingDb.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("seed\t").Append(Seed.ToString(CultureInfo.InvariantCulture)).Append('\n');
        return text.ToString();
    }
}

/// <summary>
/// A deterministic score for one episode. Scenes with nothing to score are
/// listed as silence, so a missing cue is explicit rather than a guessed track.
/// </summary>
public sealed record CueSheet
{
    public required string ScenePlanHash { get; init; }

    public required IReadOnlyList<MusicCue> Cues { get; init; }

    /// <summary>Scenes that intentionally render without music.</summary>
    public IReadOnlyList<string> SilentSceneIds { get; init; } = Array.Empty<string>();

    /// <summary>Canonical text whose hash identifies this cue sheet.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("scenePlan\t").Append(ScenePlanHash).Append('\n');
        foreach (var cue in Cues)
        {
            text.Append('\n').Append(cue.CanonicalText());
        }

        if (SilentSceneIds.Count > 0)
        {
            text.Append("\nsilence\t")
                .AppendJoin(",", SilentSceneIds)
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>SHA-256 of <see cref="CanonicalText"/>.</summary>
    public string Hash() => ArtifactContentHash.OfText(CanonicalText());

    /// <summary>Renders the cue sheet for a person reading the stored file.</summary>
    public string RenderMarkdown()
    {
        var text = new StringBuilder()
            .Append("# Music cue sheet\n\n")
            .Append("Scene plan hash: ").Append(ScenePlanHash).Append('\n')
            .Append("Cues: ").Append(
                Cues.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (var cue in Cues)
        {
            text.Append("\n## ").Append(cue.Id).Append('\n')
                .Append("- scene: ").Append(cue.SceneId).Append('\n')
                .Append("- mood: ").Append(cue.Mood).Append('\n')
                .Append("- start: ").Append(
                    cue.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" s\n")
                .Append("- duration: ").Append(
                    cue.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" s\n")
                .Append("- target level: ").Append(
                    cue.TargetLevelDbfs.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" dBFS\n")
                .Append("- duck under dialogue: ").Append(
                    cue.DuckingDb.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" dB\n")
                .Append("- seed: ").Append(
                    cue.Seed.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (SilentSceneIds.Count > 0)
        {
            text.Append("\nSilent scenes: ")
                .AppendJoin(", ", SilentSceneIds)
                .Append('\n');
        }

        return text.ToString().TrimEnd() + "\n";
    }
}

/// <summary>Planning inputs that affect cue timing and level.</summary>
public sealed record MusicOptions
{
    /// <summary>Words per minute used to derive a scene's duration.</summary>
    public double WordsPerMinute { get; init; } = 150.0;

    /// <summary>Duration assumed for a scene with no word target.</summary>
    public double DefaultSceneSeconds { get; init; } = 25.0;

    /// <summary>Shortest cue; shorter scenes are silent.</summary>
    public double MinCueSeconds { get; init; } = 10.0;

    /// <summary>Longest cue per scene.</summary>
    public double MaxCueSeconds { get; init; } = 60.0;

    /// <summary>Level every cue is normalized to before ducking.</summary>
    public double TargetLevelDbfs { get; init; } = -18.0;

    /// <summary>How far music ducks under dialogue.</summary>
    public double DuckingDb { get; init; } = -12.0;

    /// <summary>Validates the planner inputs.</summary>
    /// <exception cref="InvalidDataException">An input is outside its usable range.</exception>
    public void Validate()
    {
        if (WordsPerMinute is < 60 or > 300)
        {
            throw new InvalidDataException(
                $"Words per minute must be 60 to 300; it is {WordsPerMinute}.");
        }

        if (DefaultSceneSeconds is < 1 or > 600)
        {
            throw new InvalidDataException(
                $"Default scene duration must be 1 to 600 seconds; it is {DefaultSceneSeconds}.");
        }

        if (MinCueSeconds is < 1 or > 120 || MaxCueSeconds < MinCueSeconds)
        {
            throw new InvalidDataException(
                $"Cue length must be positive and ordered; it is {MinCueSeconds} to {MaxCueSeconds}.");
        }

        if (TargetLevelDbfs is < -40 or > -5)
        {
            throw new InvalidDataException(
                $"Target level must be -40 to -5 dBFS; it is {TargetLevelDbfs}.");
        }

        if (DuckingDb is < -30 or > 0)
        {
            throw new InvalidDataException(
                $"Ducking must be -30 to 0 dB; it is {DuckingDb}.");
        }
    }
}

/// <summary>
/// Derives music cues from a scene plan. The same plan and options always
/// produce the same ids, order, timings, moods and seeds.
/// </summary>
public static class CueSheetBuilder
{
    private static readonly (string Mood, string[] Words)[] Moods =
    {
        ("action", new[] { "chase", "fight", "run", "attack", "explode", "escape" }),
        ("tense", new[]
        {
            "tense", "tension", "threat", "threaten", "danger", "warn", "warning",
            "nervous", "quiet",
        }),
        ("mystery", new[] { "mystery", "secret", "clue", "strange", "shadow", "unknown" }),
        ("sad", new[] { "grief", "loss", "mourn", "tears", "farewell", "alone" }),
        ("hopeful", new[] { "hope", "resolve", "reunion", "dawn", "promise", "relief" }),
        ("calm", new[] { "calm", "rest", "sleep", "gentle", "morning", "peace" }),
    };

    private static readonly string[] FallbackMoods =
    {
        "tense", "mystery", "hopeful", "calm",
    };

    /// <summary>The hash that identifies a scene plan's content.</summary>
    public static string ScenePlanHash(EpisodeScenePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return ArtifactContentHash.OfText(plan.RenderMarkdown());
    }

    /// <summary>Builds the cue sheet for every scene in plan order.</summary>
    /// <exception cref="InvalidDataException">
    /// The plan has no scenes, or the options are invalid.
    /// </exception>
    public static CueSheet Create(EpisodeScenePlan plan, MusicOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        options ??= new MusicOptions();
        options.Validate();

        if (plan.Scenes.Count == 0)
        {
            throw new InvalidDataException("The scene plan has no scenes to score.");
        }

        var scenePlanHash = ScenePlanHash(plan);
        var cues = new List<MusicCue>();
        var silent = new List<string>();
        var start = 0.0;

        foreach (var scene in plan.Scenes)
        {
            var sceneSeconds = SceneSeconds(scene, options);
            if (scene.Beats.Count == 0)
            {
                silent.Add(scene.Id);
                start += sceneSeconds;
                continue;
            }

            var duration = Math.Min(sceneSeconds, options.MaxCueSeconds);
            if (duration < options.MinCueSeconds)
            {
                // A scene too short to hold a cue is silence, never shortened guesswork.
                silent.Add(scene.Id);
                start += sceneSeconds;
                continue;
            }

            cues.Add(new MusicCue
            {
                Id = $"cue-{scene.Id}",
                SceneId = scene.Id,
                Mood = MoodFor(scene),
                StartSeconds = start,
                DurationSeconds = duration,
                TargetLevelDbfs = options.TargetLevelDbfs,
                DuckingDb = options.DuckingDb,
                Seed = Seed(scene.Id, scenePlanHash),
            });
            start += sceneSeconds;
        }

        return new CueSheet
        {
            ScenePlanHash = scenePlanHash,
            Cues = cues,
            SilentSceneIds = silent,
        };
    }

    private static double SceneSeconds(EpisodeScenePlanEntry scene, MusicOptions options) =>
        scene.TargetWords is int words && words > 0
            ? Math.Max(
                1.0,
                words / options.WordsPerMinute * 60.0)
            : options.DefaultSceneSeconds;

    private static string MoodFor(EpisodeScenePlanEntry scene)
    {
        var text = string.Join(
            " ",
            new[] { scene.Objective }.Concat(scene.Beats)).ToLowerInvariant();
        // Whole tokens only: "brunch" must not match the action word "run".
        var tokens = text
            .Split(
                new[] { ' ', '\t', '\r', '\n', '.', ',', ';', ':', '!', '?', '"', '\'', '(', ')' },
                StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (mood, words) in Moods)
        {
            if (words.Any(tokens.Contains))
            {
                return mood;
            }
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(scene.Id));
        return FallbackMoods[digest[0] % FallbackMoods.Length];
    }

    private static long Seed(string sceneId, string scenePlanHash)
    {
        var bytes = SHA256.HashData(
            Encoding.UTF8.GetBytes($"{sceneId}|{scenePlanHash}"));
        return BinaryPrimitives.ReadInt64LittleEndian(bytes) & long.MaxValue;
    }
}
