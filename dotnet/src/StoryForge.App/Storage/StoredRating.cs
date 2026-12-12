using StoryForge.ShortDrama.Drafts;

namespace StoryForge.App.Storage;

/// <summary>The record that was rated and the rating now stored in it.</summary>
public sealed record StoredRating(string RecordPath, DraftRating Rating);
