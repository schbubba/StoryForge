using StoryForge.Core.Drafts;

namespace StoryForge.App.Storage;

/// <summary>Paths and record for one persisted draft.</summary>
public sealed record StoredDraft(
    string Directory,
    string RecordPath,
    string TextPath,
    DraftRecord Record);
