namespace StoryForge.ShortDrama.Timeline;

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

/// <summary>
/// One music cue. The builder lays a scene's cues end to end from the scene
/// start, so an input's start is not used; a placed clip carries the start as an
/// absolute position in the episode.
/// </summary>
public sealed record MusicClip(
    string CueId,
    string SceneId,
    string AssetId,
    string Path,
    double StartSeconds,
    double DurationSeconds,
    double DuckingDb);

/// <summary>
/// One sound effect with its mix settings. A builder input carries the effect's
/// start as an offset inside its scene; a placed clip carries it as an absolute
/// position.
/// </summary>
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
