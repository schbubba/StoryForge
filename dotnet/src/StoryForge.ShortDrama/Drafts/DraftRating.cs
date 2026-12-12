namespace StoryForge.ShortDrama.Drafts;

/// <summary>
/// A writer's verdict on one stored draft. This is the calibration signal a
/// model judge will eventually be measured against, so it is recorded with the
/// draft rather than kept in a separate spreadsheet.
/// </summary>
public sealed record DraftRating
{
    public const int MinScore = 1;
    public const int MaxScore = 5;
    public const int NotesMaxLength = 2_000;

    public DraftRating(int score, string? notes, DateTimeOffset ratedAt)
    {
        if (score is < MinScore or > MaxScore)
        {
            throw new ArgumentOutOfRangeException(
                nameof(score), score, $"Score must be between {MinScore} and {MaxScore}.");
        }

        Score = score;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        RatedAt = ratedAt;

        if (Notes is { Length: > NotesMaxLength })
        {
            throw new ArgumentException(
                $"Notes must be at most {NotesMaxLength} characters.", nameof(notes));
        }
    }

    public int Score { get; }

    public string? Notes { get; }

    public DateTimeOffset RatedAt { get; }
}
