using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Episodes;
using StoryForge.Core.Music;
using StoryForge.Core.Sfx;
using StoryForge.Core.Shots;

namespace StoryForge.Core.Timeline;

/// <summary>Render settings that affect the timeline's frame count and loudness.</summary>
public sealed record TimelineOptions
{
    /// <summary>Frames per second; assembly is deterministic at a fixed rate.</summary>
    public int Fps { get; init; } = 30;

    /// <summary>Output width in pixels.</summary>
    public int Width { get; init; } = 1280;

    /// <summary>Output height in pixels.</summary>
    public int Height { get; init; } = 720;

    /// <summary>Integrated loudness the program is normalized to.</summary>
    public double LoudnessLufs { get; init; } = -16.0;

    /// <summary>Silence before the first line of a scene.</summary>
    public double DialogueLeadInSeconds { get; init; } = 0.25;

    /// <summary>Silence between consecutive lines.</summary>
    public double DialogueGapSeconds { get; init; } = 0.15;

    /// <summary>Validates the render settings.</summary>
    /// <exception cref="InvalidDataException">A setting is outside its usable range.</exception>
    public void Validate()
    {
        if (Fps is < 1 or > 120)
        {
            throw new InvalidDataException($"Frame rate must be 1 to 120; it is {Fps}.");
        }

        if (Width is < 16 or > 7680 || Height is < 16 or > 4320
            || Width % 2 != 0 || Height % 2 != 0)
        {
            throw new InvalidDataException(
                $"Output size must be even and between 16 and 7680 by 16 and 4320; "
                + $"it is {Width}x{Height}.");
        }

        if (LoudnessLufs is < -40 or > -5)
        {
            throw new InvalidDataException(
                $"Program loudness must be -40 to -5 LUFS; it is {LoudnessLufs}.");
        }

        if (DialogueLeadInSeconds is < 0 or > 5)
        {
            throw new InvalidDataException(
                $"Dialogue lead-in must be 0 to 5 seconds; it is {DialogueLeadInSeconds}.");
        }

        if (DialogueGapSeconds is < 0 or > 5)
        {
            throw new InvalidDataException(
                $"Dialogue gap must be 0 to 5 seconds; it is {DialogueGapSeconds}.");
        }
    }
}

/// <summary>A stored still resolved to the shot it belongs to.</summary>
public sealed record TimelineStill(
    string ShotId,
    string AssetId,
    string Path);

/// <summary>A rendered dialogue line resolved to its audio file.</summary>
public sealed record TimelineDialogue(
    string LineId,
    string SceneId,
    string CharacterId,
    string Text,
    string AssetId,
    string Path,
    double DurationSeconds);

/// <summary>A rendered music cue resolved to its audio file.</summary>
public sealed record TimelineMusic(
    string CueId,
    string SceneId,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds,
    double DuckingDb);

/// <summary>A resolved sound effect placed inside its scene.</summary>
public sealed record TimelineEffect(
    string PlacementId,
    string SceneId,
    string EffectId,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds,
    double GainDb,
    double Pan);

/// <summary>One still shown for a span of the episode.</summary>
public sealed record VideoClip(
    string ShotId,
    string SceneId,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds,
    string CameraMove,
    bool FadeIn,
    bool FadeOut);

/// <summary>One spoken line placed at an absolute time.</summary>
public sealed record DialogueClip(
    string LineId,
    string SceneId,
    string CharacterId,
    string Text,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds);

/// <summary>One music cue placed at an absolute time.</summary>
public sealed record MusicClip(
    string CueId,
    string SceneId,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds,
    double DuckingDb);

/// <summary>One effect placed at an absolute time with its mix settings.</summary>
public sealed record EffectClip(
    string PlacementId,
    string SceneId,
    string EffectId,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds,
    double GainDb,
    double Pan);

/// <summary>One subtitle entry, timed to the rendered dialogue.</summary>
public sealed record SubtitleCue(double StartSeconds, double EndSeconds, string Text);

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

/// <summary>
/// Builds the episode timeline. The same scene plan, shot plan, stills, voice
/// render, cue sheet, music results and effect results always produce the same
/// JSON, frame count and duration.
/// </summary>
public static class TimelineBuilder
{
    /// <summary>Builds the timeline for one episode.</summary>
    /// <exception cref="InvalidDataException">
    /// A scene has no shots or a shot has no still, a dialogue line has no asset,
    /// a time is outside its scene, or the options are invalid.
    /// </exception>
    public static EpisodeTimeline Create(
        EpisodeScenePlan plan,
        ShotPlan shots,
        IReadOnlyList<TimelineStill> stills,
        IReadOnlyList<TimelineDialogue> dialogue,
        IReadOnlyList<TimelineMusic> music,
        IReadOnlyList<TimelineEffect> effects,
        CueSheet? cueSheet = null,
        SfxPlan? sfxPlan = null,
        TimelineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(shots);
        ArgumentNullException.ThrowIfNull(stills);
        ArgumentNullException.ThrowIfNull(dialogue);
        ArgumentNullException.ThrowIfNull(music);
        ArgumentNullException.ThrowIfNull(effects);

        options ??= new TimelineOptions();
        options.Validate();

        var scenePlanHash = ShotPlanBuilder.ScenePlanHash(plan);
        if (!string.Equals(shots.ScenePlanHash, scenePlanHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The shot plan was built from another scene plan; regenerate the shots.");
        }

        if (cueSheet is not null
            && !string.Equals(cueSheet.ScenePlanHash, scenePlanHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The cue sheet was built from another scene plan; run 'music plan' again.");
        }

        if (sfxPlan is not null
            && !string.Equals(sfxPlan.ScenePlanHash, scenePlanHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The sound-effect plan was built from another scene plan; run 'sfx plan' again.");
        }

        var stillByShot = stills
            .GroupBy(item => item.ShotId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var dialogueByScene = dialogue
            .GroupBy(item => item.SceneId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.LineId, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);
        var musicByScene = music
            .GroupBy(item => item.SceneId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.CueId, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);
        var effectsByScene = effects
            .GroupBy(item => item.SceneId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(item => item.StartSeconds)
                    .ThenBy(item => item.PlacementId, StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.Ordinal);

        var video = new List<VideoClip>();
        var dialogueClips = new List<DialogueClip>();
        var musicClips = new List<MusicClip>();
        var effectClips = new List<EffectClip>();
        var subtitles = new List<SubtitleCue>();
        var cursor = 0.0;
        long totalFrames = 0;

        foreach (var scene in plan.Scenes)
        {
            var sceneStart = cursor;
            var planned = SceneSeconds(scene);
            var sceneEnd = sceneStart + planned;

            var sceneShots = shots.Shots
                .Where(shot => string.Equals(shot.SceneId, scene.Id, StringComparison.Ordinal))
                .OrderBy(shot => shot.Number)
                .ToArray();
            if (sceneShots.Length == 0)
            {
                throw new InvalidDataException(
                    $"Scene '{scene.Id}' has no shots; run 'episode shots plan' again.");
            }

            var lineCursor = sceneStart + options.DialogueLeadInSeconds;
            if (dialogueByScene.TryGetValue(scene.Id, out var lines))
            {
                for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
                {
                    var line = lines[lineIndex];
                    ValidatePath(line.Path, $"dialogue line '{line.LineId}'");
                    if (line.DurationSeconds <= 0)
                    {
                        throw new InvalidDataException(
                            $"Dialogue line '{line.LineId}' has no positive duration.");
                    }

                    dialogueClips.Add(new DialogueClip(
                        line.LineId,
                        line.SceneId,
                        line.CharacterId,
                        line.Text,
                        line.AssetId,
                        line.Path,
                        EpisodeTimeline.Round(lineCursor),
                        EpisodeTimeline.Round(line.DurationSeconds)));
                    subtitles.Add(new SubtitleCue(
                        EpisodeTimeline.Round(lineCursor),
                        EpisodeTimeline.Round(lineCursor + line.DurationSeconds),
                        line.Text));
                    lineCursor += line.DurationSeconds
                        + (lineIndex == lines.Length - 1 ? 0 : options.DialogueGapSeconds);
                }
            }

            // Dialogue can run past the planned scene length. The scene, and so
            // every shot that fills it, grows before video is laid out; otherwise
            // concat would compress the gap between scenes.
            sceneEnd = Math.Max(sceneEnd, lineCursor + 0.25);

            // Quantise the scene to whole frames. ffmpeg emits each shot's frames
            // separately, so the declared frame count must be the sum of those
            // whole-frame durations rather than a rounded total.
            var sceneStartFrame = (long)Math.Round(
                sceneStart * options.Fps, MidpointRounding.AwayFromZero);
            var sceneFrames = Math.Max(
                1,
                (long)Math.Round(sceneEnd * options.Fps, MidpointRounding.AwayFromZero)
                - sceneStartFrame);
            sceneEnd = sceneStart + sceneFrames / (double)options.Fps;
            cursor = sceneEnd;
            totalFrames += sceneFrames;

            var targets = sceneShots.Sum(shot => Math.Max(0.1, shot.TargetSeconds));
            var shotFrame = sceneStartFrame;
            var remainingFrames = sceneFrames;
            for (var index = 0; index < sceneShots.Length; index++)
            {
                var shot = sceneShots[index];
                if (!stillByShot.TryGetValue(shot.Id, out var still))
                {
                    throw new InvalidDataException(
                        $"Shot '{shot.Id}' has no stored still; generate it before assembly.");
                }

                ValidatePath(still.Path, $"still for shot '{shot.Id}'");
                var share = Math.Max(0.1, shot.TargetSeconds) / targets;
                var last = index == sceneShots.Length - 1;
                var shotFrames = last
                    ? remainingFrames
                    : Math.Max(1, (long)Math.Round(
                        sceneFrames * share, MidpointRounding.AwayFromZero));
                // Every later shot keeps at least one frame, so the last shot
                // always absorbs the remainder instead of going negative.
                shotFrames = Math.Min(
                    shotFrames, remainingFrames - (sceneShots.Length - index - 1));
                if (shotFrames < 1)
                {
                    throw new InvalidDataException(
                        $"Shot '{shot.Id}' has no usable duration in scene '{scene.Id}'.");
                }

                video.Add(new VideoClip(
                    shot.Id,
                    scene.Id,
                    still.AssetId,
                    still.Path,
                    EpisodeTimeline.Round(shotFrame / (double)options.Fps),
                    EpisodeTimeline.Round(shotFrames / (double)options.Fps),
                    shot.CameraMove,
                    FadeIn: index == 0,
                    FadeOut: index == sceneShots.Length - 1));
                shotFrame += shotFrames;
                remainingFrames -= shotFrames;
            }

            if (musicByScene.TryGetValue(scene.Id, out var cues))
            {
                var cue = cues[0];
                ValidatePath(cue.Path, $"music cue '{cue.CueId}'");
                var duration = Math.Min(
                    cue.DurationSeconds,
                    Math.Max(0.1, sceneEnd - sceneStart));
                musicClips.Add(new MusicClip(
                    cue.CueId,
                    cue.SceneId,
                    cue.AssetId,
                    cue.Path,
                    EpisodeTimeline.Round(sceneStart),
                    EpisodeTimeline.Round(duration),
                    EpisodeTimeline.Round(cue.DuckingDb)));
            }

            if (effectsByScene.TryGetValue(scene.Id, out var placed))
            {
                foreach (var effect in placed)
                {
                    ValidatePath(effect.Path, $"sound effect '{effect.PlacementId}'");
                    var start = sceneStart + effect.StartSeconds;
                    // Frame quantisation can move a scene end by up to one frame,
                    // so a marker at the planned end is still inside the scene.
                    if (start < sceneStart - 0.001
                        || start > sceneEnd + 1.0 / options.Fps + 0.001)
                    {
                        throw new InvalidDataException(
                            $"Effect '{effect.PlacementId}' starts outside scene '{scene.Id}'.");
                    }

                    if (effect.DurationSeconds <= 0)
                    {
                        throw new InvalidDataException(
                            $"Effect '{effect.PlacementId}' has no positive duration.");
                    }

                    effectClips.Add(new EffectClip(
                        effect.PlacementId,
                        effect.SceneId,
                        effect.EffectId,
                        effect.AssetId,
                        effect.Path,
                        EpisodeTimeline.Round(start),
                        EpisodeTimeline.Round(effect.DurationSeconds),
                        EpisodeTimeline.Round(effect.GainDb),
                        EpisodeTimeline.Round(effect.Pan)));
                }
            }
        }

        var durationSeconds = EpisodeTimeline.Round(cursor);
        if (durationSeconds <= 0)
        {
            throw new InvalidDataException("The episode has no duration to render.");
        }

        return new EpisodeTimeline
        {
            ScenePlanHash = scenePlanHash,
            ShotPlanHash = shots.Hash(),
            Fps = options.Fps,
            Width = options.Width,
            Height = options.Height,
            DurationSeconds = durationSeconds,
            FrameCount = totalFrames,
            LoudnessLufs = options.LoudnessLufs,
            Video = video,
            Dialogue = dialogueClips,
            Music = musicClips,
            Effects = effectClips,
            Subtitles = subtitles,
        };
    }

    /// <summary>Scene length from its word target, matching the music cue sheet.</summary>
    public static double SceneSeconds(EpisodeScenePlanEntry scene, MusicOptions? music = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        music ??= new MusicOptions();
        return scene.TargetWords is int words && words > 0
            ? Math.Max(1.0, words / music.WordsPerMinute * 60.0)
            : music.DefaultSceneSeconds;
    }

    private static void ValidatePath(string path, string what)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidDataException($"{what} has no stored file path.");
        }
    }
}
