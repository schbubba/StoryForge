using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Music;
using StoryForge.ShortDrama.Sfx;
using StoryForge.ShortDrama.Shots;

namespace StoryForge.ShortDrama.Timeline;

/// <summary>
/// Builds the episode timeline. The same scene plan, shot plan, stills, voice
/// render, cue sheet, music results and effect results always produce the same
/// JSON, frame count and duration.
/// </summary>
public static class TimelineBuilder
{
    /// <summary>
    /// Builds the timeline for one episode. Sound-effect inputs carry their start
    /// as an offset inside their scene, music inputs are laid end to end from
    /// their scene's start, and the returned clips carry absolute positions.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// A scene has no shots or a shot has no still, a dialogue line has no asset,
    /// a time is outside its scene, or the options are invalid.
    /// </exception>
    public static EpisodeTimeline Create(
        EpisodeScenePlan plan,
        ShotPlan shots,
        IReadOnlyList<TimelineStill> stills,
        IReadOnlyList<TimelineDialogue> dialogue,
        IReadOnlyList<MusicClip> music,
        IReadOnlyList<EffectClip> effects,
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
        ValidateDialogueOrder(dialogue);
        var scenePlanHash = ValidatePlans(plan, shots, cueSheet, sfxPlan);
        var fps = options.Fps;

        // A shot's last still wins when several were generated for it.
        var stillByShot = IndexBy(stills, item => item.ShotId, group => group.Last());
        var dialogueByScene = IndexBy(
            dialogue,
            item => item.SceneId,
            group => group.OrderBy(item => item.Ordinal).ToArray());
        var musicByScene = IndexBy(
            music,
            item => item.SceneId,
            group => group.OrderBy(item => item.CueId, StringComparer.Ordinal).ToArray());
        var effectsByScene = IndexBy(
            effects,
            item => item.SceneId,
            group => group
                .OrderBy(item => item.StartSeconds)
                .ThenBy(item => item.PlacementId, StringComparer.Ordinal)
                .ToArray());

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
            var sceneShots = ShotsFor(scene, shots);
            var dialogueEnd = PlaceDialogue(
                scene, sceneStart, dialogueByScene, options, dialogueClips, subtitles);

            // Dialogue can run past the planned scene length. The scene, and so
            // every shot that fills it, grows before video is laid out; otherwise
            // concat would compress the gap between scenes.
            var frames = Quantise(
                sceneStart,
                Math.Max(sceneStart + SceneSeconds(scene), dialogueEnd + 0.25),
                fps);
            PlaceShots(scene, sceneShots, stillByShot, frames, fps, video);
            PlaceMusic(scene, sceneStart, frames.EndSeconds, musicByScene, musicClips);
            PlaceEffects(
                scene, sceneStart, frames.EndSeconds, effectsByScene, fps, effectClips);

            cursor = frames.EndSeconds;
            totalFrames += frames.FrameCount;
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
            Fps = fps,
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

    /// <summary>
    /// Groups items by <paramref name="key"/>, with each bucket built by
    /// <paramref name="bucket"/>.
    /// </summary>
    private static Dictionary<string, TValue> IndexBy<T, TValue>(
        IEnumerable<T> items,
        Func<T, string> key,
        Func<IEnumerable<T>, TValue> bucket)
    {
        return items
            .GroupBy(key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => bucket(group),
                StringComparer.Ordinal);
    }

    /// <summary>
    /// Checks that every plan came from the same scene plan, and returns that
    /// scene plan's hash.
    /// </summary>
    private static string ValidatePlans(
        EpisodeScenePlan plan,
        ShotPlan shots,
        CueSheet? cueSheet,
        SfxPlan? sfxPlan)
    {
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

        return scenePlanHash;
    }

    /// <summary>
    /// Requires one positive ordinal per line in a scene. Without this, a
    /// duplicate or missing ordinal would fall back to formatted-id order,
    /// where <c>line-100</c> sorts before <c>line-11</c>.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// A line has no positive ordinal, or two lines in a scene share one.
    /// </exception>
    private static void ValidateDialogueOrder(IReadOnlyList<TimelineDialogue> dialogue)
    {
        foreach (var line in dialogue)
        {
            if (line.Ordinal < 1)
            {
                throw new InvalidDataException(
                    $"Dialogue line '{line.LineId}' has no positive script ordinal.");
            }
        }

        var duplicate = dialogue
            .GroupBy(line => (line.SceneId, line.Ordinal))
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is null)
        {
            return;
        }

        var ids = string.Join(
            "', '",
            duplicate.Select(line => line.LineId).OrderBy(id => id, StringComparer.Ordinal));
        throw new InvalidDataException(
            $"Dialogue lines '{ids}' share ordinal {duplicate.Key.Ordinal} in scene "
            + $"'{duplicate.Key.SceneId}'.");
    }

    /// <summary>One scene's shots in play order.</summary>
    private static Shot[] ShotsFor(EpisodeScenePlanEntry scene, ShotPlan shots)
    {
        var sceneShots = shots.Shots
            .Where(shot => string.Equals(shot.SceneId, scene.Id, StringComparison.Ordinal))
            .OrderBy(shot => shot.Number)
            .ToArray();
        if (sceneShots.Length == 0)
        {
            throw new InvalidDataException(
                $"Scene '{scene.Id}' has no shots; run 'episode shots plan' again.");
        }

        return sceneShots;
    }

    /// <summary>
    /// Lays the scene's dialogue and subtitles out in line order and returns
    /// where the last line ends.
    /// </summary>
    private static double PlaceDialogue(
        EpisodeScenePlanEntry scene,
        double sceneStart,
        IReadOnlyDictionary<string, TimelineDialogue[]> dialogueByScene,
        TimelineOptions options,
        List<DialogueClip> clips,
        List<SubtitleCue> subtitles)
    {
        var lineCursor = sceneStart + options.DialogueLeadInSeconds;
        if (!dialogueByScene.TryGetValue(scene.Id, out var lines))
        {
            return lineCursor;
        }

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
            ValidatePath(line.Path, $"dialogue line '{line.LineId}'");
            if (!double.IsFinite(line.DurationSeconds) || line.DurationSeconds <= 0)
            {
                throw new InvalidDataException(
                    $"Dialogue line '{line.LineId}' has no positive duration.");
            }

            clips.Add(new DialogueClip(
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

        return lineCursor;
    }

    /// <summary>A scene's extent on the frame grid.</summary>
    private readonly record struct SceneFrames(
        long StartFrame,
        long FrameCount,
        double EndSeconds);

    /// <summary>
    /// Snaps a scene to whole frames. ffmpeg emits each shot's frames separately,
    /// so the declared frame count must be the sum of those whole-frame durations
    /// rather than a rounded total.
    /// </summary>
    private static SceneFrames Quantise(double sceneStart, double sceneEnd, int fps)
    {
        var startFrame = (long)Math.Round(sceneStart * fps, MidpointRounding.AwayFromZero);
        var frameCount = Math.Max(
            1,
            (long)Math.Round(sceneEnd * fps, MidpointRounding.AwayFromZero) - startFrame);
        return new SceneFrames(startFrame, frameCount, sceneStart + frameCount / (double)fps);
    }

    /// <summary>Splits a scene's frames between its shots by target length.</summary>
    private static void PlaceShots(
        EpisodeScenePlanEntry scene,
        IReadOnlyList<Shot> sceneShots,
        IReadOnlyDictionary<string, TimelineStill> stillByShot,
        SceneFrames frames,
        int fps,
        List<VideoClip> video)
    {
        var targets = sceneShots.Sum(shot => Math.Max(0.1, shot.TargetSeconds));
        var shotFrame = frames.StartFrame;
        var remainingFrames = frames.FrameCount;
        for (var index = 0; index < sceneShots.Count; index++)
        {
            var shot = sceneShots[index];
            if (!stillByShot.TryGetValue(shot.Id, out var still))
            {
                throw new InvalidDataException(
                    $"Shot '{shot.Id}' has no stored still; generate it before assembly.");
            }

            ValidatePath(still.Path, $"still for shot '{shot.Id}'");
            var share = Math.Max(0.1, shot.TargetSeconds) / targets;
            var last = index == sceneShots.Count - 1;
            var shotFrames = last
                ? remainingFrames
                : Math.Max(1, (long)Math.Round(
                    frames.FrameCount * share, MidpointRounding.AwayFromZero));
            // Every later shot keeps at least one frame, so the last shot
            // always absorbs the remainder instead of going negative.
            shotFrames = Math.Min(
                shotFrames, remainingFrames - (sceneShots.Count - index - 1));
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
                EpisodeTimeline.Round(shotFrame / (double)fps),
                EpisodeTimeline.Round(shotFrames / (double)fps),
                shot.CameraMove,
                FadeIn: index == 0,
                FadeOut: index == sceneShots.Count - 1));
            shotFrame += shotFrames;
            remainingFrames -= shotFrames;
        }
    }

    /// <summary>
    /// Places the scene's music cues end to end from the scene start, each
    /// clamped to the time left in the scene.
    /// </summary>
    private static void PlaceMusic(
        EpisodeScenePlanEntry scene,
        double sceneStart,
        double sceneEnd,
        IReadOnlyDictionary<string, MusicClip[]> musicByScene,
        List<MusicClip> clips)
    {
        if (!musicByScene.TryGetValue(scene.Id, out var cues))
        {
            return;
        }

        var cursor = sceneStart;
        foreach (var cue in cues)
        {
            ValidatePath(cue.Path, $"music cue '{cue.CueId}'");
            if (!double.IsFinite(cue.DurationSeconds) || cue.DurationSeconds <= 0)
            {
                throw new InvalidDataException(
                    $"Music cue '{cue.CueId}' has no positive duration.");
            }

            var remaining = sceneEnd - cursor;
            if (remaining < 0.001)
            {
                throw new InvalidDataException(
                    $"Music cue '{cue.CueId}' has no room left in scene '{scene.Id}'.");
            }

            var duration = Math.Min(cue.DurationSeconds, remaining);
            clips.Add(cue with
            {
                StartSeconds = EpisodeTimeline.Round(cursor),
                DurationSeconds = EpisodeTimeline.Round(duration),
                DuckingDb = EpisodeTimeline.Round(cue.DuckingDb),
            });
            cursor += duration;
        }
    }

    /// <summary>Places the scene's sound effects at their offsets inside it.</summary>
    private static void PlaceEffects(
        EpisodeScenePlanEntry scene,
        double sceneStart,
        double sceneEnd,
        IReadOnlyDictionary<string, EffectClip[]> effectsByScene,
        int fps,
        List<EffectClip> clips)
    {
        if (!effectsByScene.TryGetValue(scene.Id, out var placed))
        {
            return;
        }

        foreach (var effect in placed)
        {
            ValidatePath(effect.Path, $"sound effect '{effect.PlacementId}'");
            var start = sceneStart + effect.StartSeconds;
            // Frame quantisation can move a scene end by up to one frame,
            // so a marker at the planned end is still inside the scene.
            if (start < sceneStart - 0.001 || start > sceneEnd + 1.0 / fps + 0.001)
            {
                throw new InvalidDataException(
                    $"Effect '{effect.PlacementId}' starts outside scene '{scene.Id}'.");
            }

            if (!double.IsFinite(effect.DurationSeconds) || effect.DurationSeconds <= 0)
            {
                throw new InvalidDataException(
                    $"Effect '{effect.PlacementId}' has no positive duration.");
            }

            var remaining = sceneEnd - start;
            if (remaining < 0.001)
            {
                throw new InvalidDataException(
                    $"Effect '{effect.PlacementId}' has no room left in scene '{scene.Id}'.");
            }

            // Music is clamped to the scene end; an effect must be too, or a
            // marker near the end makes the renderer reject the whole episode.
            var duration = Math.Min(effect.DurationSeconds, remaining);
            clips.Add(effect with
            {
                StartSeconds = EpisodeTimeline.Round(start),
                DurationSeconds = EpisodeTimeline.Round(duration),
                GainDb = EpisodeTimeline.Round(effect.GainDb),
                Pan = EpisodeTimeline.Round(effect.Pan),
            });
        }
    }

    private static void ValidatePath(string path, string what)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidDataException($"{what} has no stored file path.");
        }
    }
}
