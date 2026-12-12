using System.Globalization;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Music;
using StoryForge.ShortDrama.Shots;
using StoryForge.ShortDrama.Timeline;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class AssemblyTimelineTests
{
    [Fact]
    public void Same_inputs_produce_byte_identical_json_and_frame_count()
    {
        var first = Build();
        var second = Build();

        Assert.Equal(first.ToJson(), second.ToJson());
        Assert.Equal(first.Hash(), second.Hash());
        Assert.Equal(360, first.FrameCount);
        Assert.Equal(12.0, first.DurationSeconds);
    }

    [Fact]
    public void Frame_count_is_derived_from_the_rounded_duration()
    {
        var plan = new EpisodeScenePlan(
            new[]
            {
                new EpisodeScenePlanEntry(
                    "scene-01", 1, null, Array.Empty<string>(), Array.Empty<string>(),
                    "Mara waits.", new[] { "A beat." }, Array.Empty<string>(), 1),
            },
            new string('b', 64),
            Array.Empty<string>(),
            1);
        var shots = ShotPlanBuilder.Create(plan, new ProjectStyleBible
        {
            VisualStyle = "grounded drama",
            Palette = "amber and teal",
            Era = "1990s",
            AspectRatio = "16:9",
        });

        var timeline = TimelineBuilder.Create(
            plan,
            shots,
            shots.Shots
                .Select(shot => new TimelineStill(shot.Id, "asset", "stills/shot.png"))
                .ToArray(),
            new[]
            {
                new TimelineDialogue(
                    "scene-01:line-01", "scene-01", "mara", "A line.",
                    "asset-line", "audio/line.wav", 1, 0.5004),
            },
            Array.Empty<MusicClip>(),
            Array.Empty<EffectClip>());

        Assert.Equal(1.0, timeline.DurationSeconds);
        Assert.Equal(30, timeline.FrameCount);
    }

    [Fact]
    public void Non_aligned_dialogue_extension_stays_on_the_frame_grid()
    {
        var plan = new EpisodeScenePlan(
            new[]
            {
                new EpisodeScenePlanEntry(
                    "scene-01", 1, null, Array.Empty<string>(), Array.Empty<string>(),
                    "Mara waits.", Array.Empty<string>(), Array.Empty<string>(), 1),
            },
            new string('b', 64),
            Array.Empty<string>(),
            150);
        var shots = ShotPlanBuilder.Create(plan, new ProjectStyleBible
        {
            VisualStyle = "grounded drama",
            Palette = "amber and teal",
            Era = "1990s",
            AspectRatio = "16:9",
        });

        // 2.21 s of dialogue pushes the scene to 2.71 s, which is 81.3 frames at
        // 30 fps. The declared total must equal the frames the clips actually render.
        var timeline = TimelineBuilder.Create(
            plan,
            shots,
            shots.Shots
                .Select(shot => new TimelineStill(shot.Id, "asset", "stills/shot.png"))
                .ToArray(),
            new[]
            {
                new TimelineDialogue(
                    "scene-01:line-01", "scene-01", "mara", "A line.",
                    "asset-line", "audio/line.wav", 1, 2.21),
            },
            Array.Empty<MusicClip>(),
            Array.Empty<EffectClip>());

        var clipFrames = timeline.Video.Sum(clip => (long)Math.Round(
            clip.DurationSeconds * timeline.Fps, MidpointRounding.AwayFromZero));
        Assert.Equal(clipFrames, timeline.FrameCount);
        Assert.Equal(81, timeline.FrameCount);
        Assert.Equal(2.7, timeline.DurationSeconds);
    }

    [Fact]
    public void Timeline_places_video_dialogue_music_and_effects_in_order()
    {
        var timeline = Build();

        Assert.Equal(4, timeline.Video.Count);
        Assert.Equal("shot-scene-01-01", timeline.Video[0].ShotId);
        Assert.Equal(0.0, timeline.Video[0].StartSeconds);
        Assert.Equal("shot-scene-01-02", timeline.Video[1].ShotId);
        Assert.Equal("shot-scene-02-01", timeline.Video[2].ShotId);
        Assert.Equal(6.0, timeline.Video[2].StartSeconds);

        var line = Assert.Single(timeline.Dialogue);
        Assert.Equal("scene-01:line-01", line.LineId);
        Assert.Equal(0.25, line.StartSeconds);
        Assert.Equal(2.0, line.DurationSeconds);

        var subtitle = Assert.Single(timeline.Subtitles);
        Assert.Equal(line.StartSeconds, subtitle.StartSeconds);
        Assert.Equal(line.StartSeconds + line.DurationSeconds, subtitle.EndSeconds);
        Assert.Equal("We should go.", subtitle.Text);

        var music = Assert.Single(timeline.Music);
        Assert.Equal(-12.0, music.DuckingDb);
        Assert.Equal(0.0, music.StartSeconds);

        var effect = Assert.Single(timeline.Effects);
        Assert.Equal(2.5, effect.StartSeconds);
        Assert.Equal(-6.0, effect.GainDb);
        Assert.Equal(0.3, effect.Pan);
    }

    [Fact]
    public void Dialogue_that_runs_past_a_scene_extends_video_without_a_gap()
    {
        var plan = Plan();
        var timeline = TimelineBuilder.Create(
            plan,
            Shots(plan),
            new[]
            {
                Still("shot-scene-01-01"), Still("shot-scene-01-02"),
                Still("shot-scene-02-01"), Still("shot-scene-02-02"),
            },
            new[]
            {
                new TimelineDialogue(
                    "scene-01:line-01", "scene-01", "mara", "A long speech.",
                    "asset-2", "audio/line.wav", 1, 10.0),
            },
            Array.Empty<MusicClip>(),
            Array.Empty<EffectClip>());

        Assert.Equal(16.5, timeline.DurationSeconds);
        Assert.Equal(10.5, timeline.Video[2].StartSeconds);
        var last = timeline.Video[^1];
        Assert.Equal(timeline.DurationSeconds, last.StartSeconds + last.DurationSeconds);
    }

    [Fact]
    public void Missing_still_fails_and_names_the_shot()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => Build(stills: new[]
            {
                Still("shot-scene-01-01"), Still("shot-scene-01-02"),
            }));

        Assert.Contains("shot-scene-02-01", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Effect_outside_its_scene_is_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => Build(effects: new[]
            {
                new EffectClip(
                    "effect-1", "scene-01", "door", "asset-4", "audio/door.wav",
                    99.0, 0.5, 0.0, 0.0),
            }));

        Assert.Contains("effect-1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_effect_that_runs_past_the_scene_end_is_clamped()
    {
        var timeline = Build(effects: new[]
        {
            new EffectClip(
                "effect-1", "scene-01", "door", "asset-4", "audio/door.wav",
                2.5, 30.0, 0.0, 0.0),
        });

        var effect = Assert.Single(timeline.Effects);
        var sceneEnd = timeline.Video
            .Where(clip => clip.SceneId == "scene-01")
            .Max(clip => clip.StartSeconds + clip.DurationSeconds);
        Assert.Equal(2.5, effect.StartSeconds, 3);
        Assert.Equal(sceneEnd, effect.StartSeconds + effect.DurationSeconds, 3);
        Assert.True(effect.DurationSeconds < 30.0);
    }

    [Fact]
    public void Shot_plan_from_another_scene_plan_is_rejected()
    {
        var plan = Plan();
        var shots = Shots(plan) with { ScenePlanHash = new string('a', 64) };

        var exception = Assert.Throws<InvalidDataException>(
            () => TimelineBuilder.Create(
                plan,
                shots,
                new[] { Still("shot-scene-01-01"), Still("shot-scene-02-01") },
                Array.Empty<TimelineDialogue>(),
                Array.Empty<MusicClip>(),
                Array.Empty<EffectClip>()));

        Assert.Contains("another scene plan", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_scene_places_every_music_cue_in_order()
    {
        var timeline = Build(music: new[]
        {
            new MusicClip(
                "cue-scene-01", "scene-01", "asset-3", "audio/music.wav",
                0.0, 2.0, -12.0),
            new MusicClip(
                "cue-scene-01-tag", "scene-01", "asset-5", "audio/tag.wav",
                0.0, 30.0, -6.0),
        });

        Assert.Equal(2, timeline.Music.Count);
        var first = timeline.Music[0];
        var second = timeline.Music[1];
        Assert.Equal("cue-scene-01", first.CueId);
        Assert.Equal(0.0, first.StartSeconds, 3);
        Assert.Equal(2.0, first.DurationSeconds, 3);

        // The extra cue follows the first and is clamped to the scene's end.
        var sceneEnd = timeline.Video
            .Where(clip => clip.SceneId == "scene-01")
            .Max(clip => clip.StartSeconds + clip.DurationSeconds);
        Assert.Equal("cue-scene-01-tag", second.CueId);
        Assert.Equal(first.StartSeconds + first.DurationSeconds, second.StartSeconds, 3);
        Assert.Equal(sceneEnd, second.StartSeconds + second.DurationSeconds, 3);
    }

    [Fact]
    public void Music_cues_that_do_not_fit_the_scene_are_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(() => Build(music: new[]
        {
            new MusicClip(
                "cue-scene-01", "scene-01", "asset-3", "audio/music.wav",
                0.0, 30.0, -12.0),
            new MusicClip(
                "cue-scene-01-tag", "scene-01", "asset-5", "audio/tag.wav",
                0.0, 30.0, -6.0),
        }));

        Assert.Contains("cue-scene-01-tag", exception.Message, StringComparison.Ordinal);
        Assert.Contains("no room left", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Music_cue_without_a_positive_duration_is_rejected(double duration)
    {
        var exception = Assert.Throws<InvalidDataException>(() => Build(music: new[]
        {
            new MusicClip(
                "cue-scene-01", "scene-01", "asset-3", "audio/music.wav",
                0.0, duration, -12.0),
        }));

        Assert.Contains("cue-scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("positive duration", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_dialogue_ordinals_are_rejected_instead_of_reordered()
    {
        var exception = Assert.Throws<InvalidDataException>(() => Build(dialogue: new[]
        {
            new TimelineDialogue(
                "scene-01:line-02", "scene-01", "mara", "Second.", "asset-a",
                "audio/two.wav", 2, 0.5),
            new TimelineDialogue(
                "scene-01:line-01", "scene-01", "mara", "First.", "asset-b",
                "audio/one.wav", 2, 0.5),
        }));

        Assert.Contains(
            "'scene-01:line-01', 'scene-01:line-02'",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains("ordinal 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_scene_may_start_at_ordinal_one()
    {
        var timeline = Build(dialogue: new[]
        {
            new TimelineDialogue(
                "scene-01:line-01", "scene-01", "mara", "First scene.", "asset-a",
                "audio/one.wav", 1, 1.0),
            new TimelineDialogue(
                "scene-02:line-01", "scene-02", "mara", "Second scene.", "asset-b",
                "audio/two.wav", 1, 1.0),
        });

        Assert.Equal(2, timeline.Dialogue.Count);
        Assert.Equal("scene-02:line-01", timeline.Dialogue[1].LineId);
        Assert.True(timeline.Dialogue[1].StartSeconds > timeline.Dialogue[0].StartSeconds);
    }

    [Fact]
    public void Dialogue_without_a_positive_ordinal_is_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(() => Build(dialogue: new[]
        {
            new TimelineDialogue(
                "scene-01:line-01", "scene-01", "mara", "First.", "asset-a",
                "audio/one.wav", 0, 0.5),
        }));

        Assert.Contains(
            "positive script ordinal", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dialogue_keeps_script_order_in_a_scene_with_more_than_ninety_nine_lines()
    {
        var plan = new EpisodeScenePlan(
            new[]
            {
                new EpisodeScenePlanEntry(
                    "scene-01", 1, null, Array.Empty<string>(), Array.Empty<string>(),
                    "Mara waits.", Array.Empty<string>(), Array.Empty<string>(), 1),
            },
            new string('b', 64),
            Array.Empty<string>(),
            150);
        var shots = ShotPlanBuilder.Create(plan, new ProjectStyleBible
        {
            VisualStyle = "grounded drama",
            Palette = "amber and teal",
            Era = "1990s",
            AspectRatio = "16:9",
        });

        // Formatted ids sort line-100 before line-11, so only the ordinal can
        // keep script order. Supply them in reverse to prove the builder sorts.
        var lines = Enumerable
            .Range(1, 101)
            .Reverse()
            .Select(ordinal => new TimelineDialogue(
                string.Create(CultureInfo.InvariantCulture, $"scene-01:line-{ordinal:00}"),
                "scene-01", "mara", $"Line {ordinal}.",
                "asset-line", "audio/line.wav", ordinal, 0.05))
            .ToArray();

        var timeline = TimelineBuilder.Create(
            plan,
            shots,
            shots.Shots
                .Select(shot => new TimelineStill(shot.Id, "asset", "stills/shot.png"))
                .ToArray(),
            lines,
            Array.Empty<MusicClip>(),
            Array.Empty<EffectClip>());

        var expected = Enumerable
            .Range(1, 101)
            .Select(ordinal => string.Create(
                CultureInfo.InvariantCulture, $"scene-01:line-{ordinal:00}"));
        Assert.Equal(101, timeline.Dialogue.Count);
        Assert.Equal(expected, timeline.Dialogue.Select(clip => clip.LineId));
        Assert.Equal("scene-01:line-100", timeline.Dialogue[99].LineId);
        Assert.Equal(
            timeline.Dialogue.Select(clip => clip.Text),
            timeline.Subtitles.Select(cue => cue.Text));
    }

    private static EpisodeTimeline Build(
        IReadOnlyList<TimelineStill>? stills = null,
        IReadOnlyList<EffectClip>? effects = null,
        IReadOnlyList<MusicClip>? music = null,
        IReadOnlyList<TimelineDialogue>? dialogue = null)
    {
        var plan = Plan();
        return TimelineBuilder.Create(
            plan,
            Shots(plan),
            stills ?? new[]
            {
                Still("shot-scene-01-01"), Still("shot-scene-01-02"),
                Still("shot-scene-02-01"), Still("shot-scene-02-02"),
            },
            dialogue ?? new[]
            {
                new TimelineDialogue(
                    "scene-01:line-01", "scene-01", "mara", "We should go.",
                    "asset-2", "audio/line.wav", 1, 2.0),
            },
            music ?? new[]
            {
                new MusicClip(
                    "cue-scene-01", "scene-01", "asset-3", "audio/music.wav",
                    0.0, 30.0, -12.0),
            },
            effects ?? new[]
            {
                new EffectClip(
                    "effect-1", "scene-01", "door", "asset-4", "audio/door.wav",
                    2.5, 0.5, -6.0, 0.3),
            });
    }

    private static TimelineStill Still(string shotId) =>
        new(shotId, $"asset-{shotId}", $"stills/{shotId}.png");

    private static EpisodeScenePlan Plan() => new(
        new[]
        {
            new EpisodeScenePlanEntry(
                "scene-01", 1, "switchboard", new[] { "mara" }, Array.Empty<string>(),
                "Mara takes the call.", new[] { "The switchboard hums." },
                Array.Empty<string>(), 15),
            new EpisodeScenePlanEntry(
                "scene-02", 2, "switchboard", new[] { "mara" }, Array.Empty<string>(),
                "Mara answers.", new[] { "She finds the tape." },
                Array.Empty<string>(), 15),
        },
        new string('b', 64),
        Array.Empty<string>(),
        600);

    private static ShotPlan Shots(EpisodeScenePlan plan)
    {
        var style = new ProjectStyleBible
        {
            VisualStyle = "grounded drama",
            Palette = "amber and teal",
            Era = "1990s",
            AspectRatio = "16:9",
        };
        return ShotPlanBuilder.Create(plan, style);
    }
}
