namespace StoryForge.App.Storage;

/// <summary>Where durable draft records are written.</summary>
public sealed record DraftStoreOptions
{
    /// <summary>Root directory; resolved against the process working directory.</summary>
    public string Directory { get; init; } = "drafts";

    /// <summary>Largest UTF-8 draft.md this store will write.</summary>
    public int MaxDraftBytes { get; init; } = 8 * 1024 * 1024;
}
