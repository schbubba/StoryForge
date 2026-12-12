namespace StoryForge.ShortDrama.Timeline;

// Stills and dialogue are the two inputs whose placed form differs from what the
// builder is given: a still becomes a VideoClip that adds camera and fades, and a
// dialogue line only learns its start time while the builder lays the scene out.
// Music and sound effects are supplied and stored as MusicClip and EffectClip.

/// <summary>A stored still resolved to the shot it belongs to.</summary>
public sealed record TimelineStill(
    string ShotId,
    string AssetId,
    string Path);

/// <summary>
/// A rendered dialogue line resolved to its audio file. <c>Ordinal</c> is the
/// line's position in its scene's script: the builder lays lines out in that
/// order, not in formatted-id order, where <c>line-100</c> sorts before
/// <c>line-11</c>.
/// </summary>
public sealed record TimelineDialogue(
    string LineId,
    string SceneId,
    string CharacterId,
    string Text,
    string AssetId,
    string Path,
    int Ordinal,
    double DurationSeconds);
