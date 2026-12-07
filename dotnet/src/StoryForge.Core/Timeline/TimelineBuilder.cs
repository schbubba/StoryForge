using StoryForge.Core.Episodes;
using StoryForge.Core.Music;
using StoryForge.Core.Sfx;
using StoryForge.Core.Shots;

namespace StoryForge.Core.Timeline;

/// <summary>
/// Builds the episode timeline. The same scene plan, shot plan, stills, voice
/// render, cue sheet, music results and effect results always produce the same
/// JSON, frame count and duration.
/// </summary>
public static class TimelineBuilder
{
    /// <summary>
    /// Builds the timeline for one episode. Music and effect inputs carry their
    /// scene-relative start in <c>StartSeconds</c>; the returned clips carry
    /// absolute positions.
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
                musicClips.Add(cue with
                {
                    StartSeconds = EpisodeTimeline.Round(sceneStart),
                    DurationSeconds = EpisodeTimeline.Round(duration),
                    DuckingDb = EpisodeTimeline.Round(cue.DuckingDb),
                });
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

                    effectClips.Add(effect with
                    {
                        StartSeconds = EpisodeTimeline.Round(start),
                        DurationSeconds = EpisodeTimeline.Round(effect.DurationSeconds),
                        GainDb = EpisodeTimeline.Round(effect.GainDb),
                        Pan = EpisodeTimeline.Round(effect.Pan),
                    });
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
