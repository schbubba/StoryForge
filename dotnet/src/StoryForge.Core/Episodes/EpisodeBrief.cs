namespace StoryForge.Core.Episodes;

/// <summary>
/// Everything one episode draft is written from: what the episode is, how it
/// should feel, how long it should be and what it must not break.
/// </summary>
/// <remarks>
/// Instances are validated on creation, so one that exists is always usable by
/// the prompt builder. Text is trimmed once here rather than at prompt time.
/// </remarks>
public sealed record EpisodeBrief
{
    /// <summary>Longest accepted episode title.</summary>
    public const int TitleMaxLength = 200;

    /// <summary>Longest accepted premise.</summary>
    public const int PremiseMaxLength = 2_000;

    /// <summary>Longest accepted tone description.</summary>
    public const int ToneMaxLength = 500;

    /// <summary>Longest accepted single constraint.</summary>
    public const int ConstraintMaxLength = 200;

    /// <summary>Most constraints one brief may carry.</summary>
    public const int MaxConstraints = 50;

    private EpisodeBrief(
        string title,
        string premise,
        string? tone,
        EpisodeLength? length,
        IReadOnlyList<string> constraints)
    {
        Title = title;
        Premise = premise;
        Tone = tone;
        Length = length;
        Constraints = constraints;
    }

    /// <summary>Episode title, trimmed.</summary>
    public string Title { get; }

    /// <summary>The story seed, trimmed.</summary>
    public string Premise { get; }

    /// <summary>Tone and register guidance, or <see langword="null"/> when none was given.</summary>
    public string? Tone { get; }

    /// <summary>Requested length, or <see langword="null"/> when none was given.</summary>
    public EpisodeLength? Length { get; }

    /// <summary>Constraints in the order the author wrote them; never <see langword="null"/>.</summary>
    public IReadOnlyList<string> Constraints { get; }

    /// <summary>Creates a brief, or throws when any field is unusable.</summary>
    /// <exception cref="ArgumentException">A required field is blank or too long, or a constraint is unusable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Too many constraints were supplied.</exception>
    public static EpisodeBrief Create(
        string title,
        string premise,
        string? tone = null,
        EpisodeLength? length = null,
        IEnumerable<string>? constraints = null)
    {
        return new EpisodeBrief(
            Required(title, nameof(title), "Title", TitleMaxLength),
            Required(premise, nameof(premise), "Premise", PremiseMaxLength),
            Optional(tone, nameof(tone), "Tone", ToneMaxLength),
            length,
            ValidateConstraints(constraints));
    }

    private static string Required(string? value, string parameter, string name, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException($"{name} is required.", parameter);
        }

        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {maxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        return trimmed;
    }

    private static string? Optional(string? value, string parameter, string name, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {maxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        return trimmed;
    }

    private static IReadOnlyList<string> ValidateConstraints(IEnumerable<string>? constraints)
    {
        if (constraints is null)
        {
            return Array.Empty<string>();
        }

        var items = constraints.ToArray();
        if (items.Length > MaxConstraints)
        {
            throw new ArgumentOutOfRangeException(
                nameof(constraints), items.Length, $"At most {MaxConstraints} constraints are accepted.");
        }

        for (var index = 0; index < items.Length; index++)
        {
            var trimmed = items[index]?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                throw new ArgumentException(
                    $"Constraint {index + 1} is empty.", nameof(constraints));
            }

            if (trimmed.Length > ConstraintMaxLength)
            {
                throw new ArgumentException(
                    $"Constraint {index + 1} must be at most {ConstraintMaxLength} characters; it is {trimmed.Length}.",
                    nameof(constraints));
            }

            items[index] = trimmed;
        }

        return Array.AsReadOnly(items);
    }
}
