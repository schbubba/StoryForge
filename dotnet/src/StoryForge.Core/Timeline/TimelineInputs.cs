namespace StoryForge.Core.Timeline;

// Stills and dialogue are the two inputs whose placed form differs from what the
// builder is given: a still becomes a VideoClip that adds camera and fades, and a
// dialogue line only learns its start time while the builder lays the scene out.
// Music and sound effects are supplied and stored as MusicClip and EffectClip.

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
