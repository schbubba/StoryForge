using System.Globalization;
using System.Text;
using System.Text.Json;
using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Timeline;

/// <summary>
/// A complete, deterministic assembly plan: every clip is resolved to a stored
/// file and an absolute time, so rendering never re-derives the story plan.
/// </summary>
public sealed record EpisodeTimeline
{
    public const int SchemaVersion = 1;

    public int Version { get; init; } = SchemaVersion;

    public required string ScenePlanHash { get; init; }

    public required string ShotPlanHash { get; init; }

    public required int Fps { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required double DurationSeconds { get; init; }

    public required long FrameCount { get; init; }

    public required double LoudnessLufs { get; init; }

    public required IReadOnlyList<VideoClip> Video { get; init; }

    public required IReadOnlyList<DialogueClip> Dialogue { get; init; }

    public required IReadOnlyList<MusicClip> Music { get; init; }

    public required IReadOnlyList<EffectClip> Effects { get; init; }

    public required IReadOnlyList<SubtitleCue> Subtitles { get; init; }

    /// <summary>
    /// Canonical JSON. Lists are already in deterministic order, and the writer
    /// is fixed, so identical inputs produce byte-identical output.
    /// </summary>
    public string ToJson()
    {
        var payload = new
        {
            version = Version,
            scenePlanHash = ScenePlanHash,
            shotPlanHash = ShotPlanHash,
            fps = Fps,
            width = Width,
            height = Height,
            durationSeconds = Round(DurationSeconds),
            frameCount = FrameCount,
            loudnessLufs = Round(LoudnessLufs),
            video = Video.Select(clip => new
            {
                shotId = clip.ShotId,
                sceneId = clip.SceneId,
                assetId = clip.AssetId,
                path = clip.Path,
                startSeconds = Round(clip.StartSeconds),
                durationSeconds = Round(clip.DurationSeconds),
                cameraMove = clip.CameraMove,
                fadeIn = clip.FadeIn,
                fadeOut = clip.FadeOut,
            }),
            dialogue = Dialogue.Select(clip => new
            {
                lineId = clip.LineId,
                sceneId = clip.SceneId,
                characterId = clip.CharacterId,
                text = clip.Text,
                assetId = clip.AssetId,
                path = clip.Path,
                startSeconds = Round(clip.StartSeconds),
                durationSeconds = Round(clip.DurationSeconds),
            }),
            music = Music.Select(clip => new
            {
                cueId = clip.CueId,
                sceneId = clip.SceneId,
                assetId = clip.AssetId,
                path = clip.Path,
                startSeconds = Round(clip.StartSeconds),
                durationSeconds = Round(clip.DurationSeconds),
                duckingDb = Round(clip.DuckingDb),
            }),
            effects = Effects.Select(clip => new
            {
                placementId = clip.PlacementId,
                sceneId = clip.SceneId,
                effectId = clip.EffectId,
                assetId = clip.AssetId,
                path = clip.Path,
                startSeconds = Round(clip.StartSeconds),
                durationSeconds = Round(clip.DurationSeconds),
                gainDb = Round(clip.GainDb),
                pan = Round(clip.Pan),
            }),
            subtitles = Subtitles.Select(cue => new
            {
                startSeconds = Round(cue.StartSeconds),
                endSeconds = Round(cue.EndSeconds),
                text = cue.Text,
            }),
        };

        return JsonSerializer.Serialize(payload);
    }

    /// <summary>SHA-256 of the canonical JSON; the stored timeline's identity.</summary>
    public string Hash() => ArtifactContentHash.OfText(ToJson());

    /// <summary>Renders a readable summary beside the JSON.</summary>
    public string RenderMarkdown()
    {
        var text = new StringBuilder()
            .Append("# Episode timeline\n\n")
            .Append("Scene plan hash: ").Append(ScenePlanHash).Append('\n')
            .Append("Shot plan hash: ").Append(ShotPlanHash).Append('\n')
            .Append("Duration: ").Append(
                DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append(" s\n")
            .Append("Frames: ").Append(FrameCount.ToString(CultureInfo.InvariantCulture))
            .Append(" at ").Append(Fps.ToString(CultureInfo.InvariantCulture)).Append(" fps\n")
            .Append("Loudness: ").Append(
                LoudnessLufs.ToString("0.###", CultureInfo.InvariantCulture)).Append(" LUFS\n")
            .Append("Video clips: ").Append(Video.Count.ToString(CultureInfo.InvariantCulture))
            .Append('\n')
            .Append("Dialogue clips: ").Append(
                Dialogue.Count.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("Music clips: ").Append(Music.Count.ToString(CultureInfo.InvariantCulture))
            .Append('\n')
            .Append("Effects: ").Append(Effects.Count.ToString(CultureInfo.InvariantCulture))
            .Append('\n')
            .Append("Subtitles: ").Append(Subtitles.Count.ToString(CultureInfo.InvariantCulture))
            .Append('\n');

        foreach (var clip in Video)
        {
            text.Append("\n## ").Append(clip.ShotId).Append('\n')
                .Append("- scene: ").Append(clip.SceneId).Append('\n')
                .Append("- start: ").Append(
                    clip.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" s\n")
                .Append("- duration: ").Append(
                    clip.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" s\n")
                .Append("- camera: ").Append(clip.CameraMove).Append('\n')
                .Append("- asset: ").Append(clip.AssetId).Append('\n');
        }

        return text.ToString().TrimEnd() + "\n";
    }

    /// <summary>Formats a number with at most millisecond precision.</summary>
    public static double Round(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);
}
