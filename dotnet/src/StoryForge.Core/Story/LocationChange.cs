using StoryForge.Core.Common;

namespace StoryForge.Core.Story;

/// <summary>
/// One recorded change to a location, kept so a story event can alter what a
/// place is without rewriting its original description.
/// </summary>
public sealed record LocationChange
{
    /// <summary>Longest accepted change summary.</summary>
    public const int SummaryMaxLength = 500;

    private LocationChange(DateTimeOffset changedAt, string summary)
    {
        ChangedAt = changedAt;
        Summary = summary;
    }

    /// <summary>When the change was recorded, in UTC.</summary>
    public DateTimeOffset ChangedAt { get; }

    /// <summary>What changed, for example "The east window was broken".</summary>
    public string Summary { get; }

    /// <summary>Creates a change entry, or throws when the summary is unusable.</summary>
    /// <exception cref="ArgumentException">The summary is blank or too long.</exception>
    public static LocationChange Create(DateTimeOffset changedAt, string summary) =>
        new(
            changedAt,
            TextValue.Required(summary, nameof(summary), "Change summary", SummaryMaxLength));
}
