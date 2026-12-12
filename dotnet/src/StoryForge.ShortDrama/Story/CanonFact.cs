using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Story;

/// <summary>
/// One statement about the story world, kept with its subject, the artifact or
/// run that produced it, an explicit approval decision and an optional link to
/// the fact it supersedes. A new fact is always proposed; only an explicit
/// approval makes it authoritative.
/// </summary>
public sealed record CanonFact
{
    /// <summary>Longest accepted statement.</summary>
    public const int StatementMaxLength = 2_000;

    /// <summary>Longest accepted subject label.</summary>
    public const int SubjectMaxLength = 200;

    /// <summary>Longest accepted source label.</summary>
    public const int SourceMaxLength = 200;

    /// <summary>Longest accepted decision note.</summary>
    public const int DecisionNoteMaxLength = 500;

    private CanonFact(
        string id,
        string statement,
        string subject,
        string source,
        CanonFactStatus status,
        string? supersedesId,
        DateTimeOffset createdAt,
        DateTimeOffset? decidedAt,
        string? decisionNote)
    {
        Id = id;
        Statement = statement;
        Subject = subject;
        Source = source;
        Status = status;
        SupersedesId = supersedesId;
        CreatedAt = createdAt;
        DecidedAt = decidedAt;
        DecisionNote = decisionNote;
    }

    /// <summary>Stable, project-local fact identifier.</summary>
    public string Id { get; }

    /// <summary>The claim itself, trimmed.</summary>
    public string Statement { get; }

    /// <summary>What the claim is about, such as a character or place.</summary>
    public string Subject { get; }

    /// <summary>The artifact, version or run that produced the claim.</summary>
    public string Source { get; }

    /// <summary>Approval state; a new fact starts <see cref="CanonFactStatus.Proposed"/>.</summary>
    public CanonFactStatus Status { get; }

    /// <summary>Id of the fact this one supersedes, or <see langword="null"/>.</summary>
    public string? SupersedesId { get; }

    /// <summary>When the fact was recorded, in UTC.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>When the fact was approved or rejected, in UTC.</summary>
    public DateTimeOffset? DecidedAt { get; }

    /// <summary>Optional note recorded with the decision.</summary>
    public string? DecisionNote { get; }

    /// <summary>Whether the fact is authoritative canon.</summary>
    public bool IsApproved => Status == CanonFactStatus.Approved;

    /// <summary>Creates a proposed fact, or throws when a field is unusable.</summary>
    /// <exception cref="ArgumentException">
    /// The id, statement, subject or source is unusable, or the superseded id is
    /// not a slug.
    /// </exception>
    public static CanonFact Create(
        string id,
        string statement,
        string subject,
        string source,
        DateTimeOffset createdAt,
        string? supersedesId = null) =>
        new(
            SlugId.Validate(id, nameof(id), "Canon fact id"),
            TextValue.Required(
                statement,
                nameof(statement),
                "Canon statement",
                StatementMaxLength),
            TextValue.Required(subject, nameof(subject), "Canon subject", SubjectMaxLength),
            TextValue.Required(source, nameof(source), "Canon source", SourceMaxLength),
            CanonFactStatus.Proposed,
            SlugId.Optional(
                supersedesId,
                nameof(supersedesId),
                "Superseded canon id"),
            createdAt,
            null,
            null);

    /// <summary>Records an explicit approval or rejection.</summary>
    /// <exception cref="ArgumentException">
    /// The status is <see cref="CanonFactStatus.Proposed"/> or the note is too long.
    /// </exception>
    /// <exception cref="InvalidOperationException">The fact is already decided.</exception>
    public CanonFact Decide(
        CanonFactStatus status,
        DateTimeOffset decidedAt,
        string? note = null)
    {
        if (status is not (CanonFactStatus.Approved or CanonFactStatus.Rejected))
        {
            throw new ArgumentException(
                "A canon decision must approve or reject the fact.",
                nameof(status));
        }

        if (Status != CanonFactStatus.Proposed)
        {
            throw new InvalidOperationException(
                $"Canon fact '{Id}' was already {Status.ToString().ToLowerInvariant()}.");
        }

        if (decidedAt < CreatedAt)
        {
            throw new ArgumentException(
                "A canon decision cannot predate the fact.",
                nameof(decidedAt));
        }

        return new CanonFact(
            Id,
            Statement,
            Subject,
            Source,
            status,
            SupersedesId,
            CreatedAt,
            decidedAt,
            TextValue.Optional(
                note,
                nameof(note),
                "Canon decision note",
                DecisionNoteMaxLength));
    }
}
