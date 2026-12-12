namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// One event of a streaming draft: either more text, or the completed draft.
/// </summary>
/// <remarks>
/// A draft emits zero or more <see cref="EpisodeDraftDelta"/> events followed by
/// exactly one <see cref="EpisodeDraftCompleted"/>. A stream that ends without
/// that terminal event never reports success.
/// </remarks>
public abstract record EpisodeDraftEvent;

/// <summary>Text produced by one streamed frame.</summary>
public sealed record EpisodeDraftDelta(string Text) : EpisodeDraftEvent;

/// <summary>The terminal event, carrying the complete draft and its provenance.</summary>
public sealed record EpisodeDraftCompleted(EpisodeDraft Draft) : EpisodeDraftEvent;
