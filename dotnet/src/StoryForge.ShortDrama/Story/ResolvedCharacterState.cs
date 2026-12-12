namespace StoryForge.ShortDrama.Story;

/// <summary>
/// The character state in effect for an episode and optional scene, together
/// with where it came from. The stored rows are never rewritten.
/// </summary>
public sealed record ResolvedCharacterState(CharacterState State, CharacterStateOrigin Origin);
