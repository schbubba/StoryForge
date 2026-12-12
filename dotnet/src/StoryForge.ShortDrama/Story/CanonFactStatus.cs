namespace StoryForge.ShortDrama.Story;

/// <summary>Where a canon fact stands in the approval workflow.</summary>
public enum CanonFactStatus
{
    /// <summary>Recorded, but not authoritative yet.</summary>
    Proposed,

    /// <summary>Explicitly approved and authoritative.</summary>
    Approved,

    /// <summary>Explicitly rejected and never authoritative.</summary>
    Rejected,
}
