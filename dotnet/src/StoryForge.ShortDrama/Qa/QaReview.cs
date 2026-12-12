namespace StoryForge.ShortDrama.Qa;

/// <summary>A human decision on one artifact version.</summary>
public enum QaReviewDecision
{
    Approved = 0,
    Rejected,
    RevisionRequested,
}

/// <summary>
/// One append-only human review. The content hash makes the decision apply to
/// exactly the text the reviewer saw; a regenerated artifact cannot inherit it.
/// </summary>
public sealed record QaReview
{
    public const int NotesMaxLength = 2_000;
    public const int ReviewerMaxLength = 200;

    public required string ArtifactId { get; init; }

    public required string ContentHash { get; init; }

    public required QaReviewDecision Decision { get; init; }

    public required string Reviewer { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    /// <summary>Append order within one review directory; higher is newer.</summary>
    public long Sequence { get; init; }

    /// <summary>
    /// True when the decision asks the author to revise. A rejection always
    /// creates a revision request; the decision still records that it was rejected.
    /// </summary>
    public bool RevisionRequested { get; init; }

    /// <summary>Required for a rejection or a revision request.</summary>
    public string? Notes { get; init; }

    public static QaReview Create(
        string artifactId,
        string contentHash,
        QaReviewDecision decision,
        string reviewer,
        DateTimeOffset decidedAt,
        string? notes = null,
        long sequence = 0)
    {
        if (string.IsNullOrWhiteSpace(artifactId))
        {
            throw new ArgumentException("Artifact id is required.", nameof(artifactId));
        }

        if (contentHash is null || contentHash.Length != 64
            || !contentHash.All(character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new ArgumentException(
                "Content hash must be a lowercase SHA-256 hex digest.",
                nameof(contentHash));
        }

        if (!Enum.IsDefined(decision))
        {
            throw new ArgumentOutOfRangeException(nameof(decision));
        }

        if (string.IsNullOrWhiteSpace(reviewer))
        {
            throw new ArgumentException("Reviewer is required.", nameof(reviewer));
        }

        var trimmedReviewer = reviewer.Trim();
        if (trimmedReviewer.Length > ReviewerMaxLength)
        {
            throw new ArgumentException(
                $"Reviewer must be at most {ReviewerMaxLength} characters.",
                nameof(reviewer));
        }

        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes is { Length: > NotesMaxLength })
        {
            throw new ArgumentException(
                $"Notes must be at most {NotesMaxLength} characters.", nameof(notes));
        }

        if (decision is QaReviewDecision.Rejected or QaReviewDecision.RevisionRequested
            && trimmedNotes is null)
        {
            throw new ArgumentException(
                "A rejection or revision request requires notes.", nameof(notes));
        }

        return new QaReview
        {
            ArtifactId = artifactId.Trim(),
            ContentHash = contentHash,
            Decision = decision,
            Reviewer = trimmedReviewer,
            DecidedAt = decidedAt,
            Sequence = sequence,
            RevisionRequested = decision is QaReviewDecision.Rejected
                or QaReviewDecision.RevisionRequested,
            Notes = trimmedNotes,
        };
    }

    public void Validate() => _ = Create(
        ArtifactId, ContentHash, Decision, Reviewer, DecidedAt, Notes, Sequence);
}

/// <summary>The state of one artifact after combining the current hash and reviews.</summary>
public sealed record QaReviewState(
    string ArtifactId,
    string CurrentHash,
    QaReviewDecision? Decision,
    QaReview? Review,
    bool IsCurrent,
    bool IsApproved)
{
    public bool IsStale => Review is not null && !IsCurrent;
}
