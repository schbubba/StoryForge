namespace StoryForge.ShortDrama.Qa;

/// <summary>A human score bound to the exact artifact content it judged.</summary>
public sealed record QaRating
{
    public const int MinScore = 1;
    public const int MaxScore = 5;
    public const int NotesMaxLength = 2_000;

    public required string ArtifactId { get; init; }

    public required string ContentHash { get; init; }

    public required int Score { get; init; }

    public required DateTimeOffset RatedAt { get; init; }

    public string? Notes { get; init; }

    public static QaRating Create(
        string artifactId,
        string contentHash,
        int score,
        DateTimeOffset ratedAt,
        string? notes = null)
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

        if (score is < MinScore or > MaxScore)
        {
            throw new ArgumentOutOfRangeException(
                nameof(score), score, $"Score must be between {MinScore} and {MaxScore}.");
        }

        var trimmed = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmed is { Length: > NotesMaxLength })
        {
            throw new ArgumentException(
                $"Notes must be at most {NotesMaxLength} characters.", nameof(notes));
        }

        return new QaRating
        {
            ArtifactId = artifactId.Trim(),
            ContentHash = contentHash,
            Score = score,
            RatedAt = ratedAt,
            Notes = trimmed,
        };
    }

    public void Validate() => _ = Create(ArtifactId, ContentHash, Score, RatedAt, Notes);
}
