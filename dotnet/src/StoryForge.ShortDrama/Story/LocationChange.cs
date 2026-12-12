using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Story;

/// <summary>
/// One recorded change to a location, kept so a story event can alter what a
/// place is without rewriting its original description.
/// </summary>
public sealed record LocationChange
{
    /// <summary>Longest accepted change summary.</summary>
    public const int SummaryMaxLength = 500;

    private LocationChange(DateTimeOffset changedAt, string summary, string? episodeId)
    {
        ChangedAt = changedAt;
        Summary = summary;
        EpisodeId = episodeId;
    }

    /// <summary>When the change was recorded, in UTC.</summary>
    public DateTimeOffset ChangedAt { get; }

    /// <summary>What changed, for example "The east window was broken".</summary>
    public string Summary { get; }

    /// <summary>
    /// The episode the change belongs to, when it was recorded with one. A
    /// change without it predates episode provenance and can only be treated as
    /// prior history.
    /// </summary>
    public string? EpisodeId { get; }

    /// <summary>Creates a change entry, or throws when the summary is unusable.</summary>
    /// <exception cref="ArgumentException">The summary is blank or too long.</exception>
    public static LocationChange Create(
        DateTimeOffset changedAt,
        string summary,
        string? episodeId = null) =>
        new(
            changedAt,
            TextValue.Required(summary, nameof(summary), "Change summary", SummaryMaxLength),
            TextValue.Optional(episodeId, nameof(episodeId), "Episode id", 100));
}
