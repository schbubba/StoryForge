using System.Text.RegularExpressions;
using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Everything one episode draft is written from: what the episode is, how it
/// should feel, how long it should be, who is in it and what it must not break.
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

    /// <summary>Most cast members one brief may carry.</summary>
    public const int MaxCastMembers = 24;

    /// <summary>Longest accepted banned term or required mention.</summary>
    public const int TermMaxLength = 100;

    /// <summary>Most banned terms one brief may carry.</summary>
    public const int MaxBannedTerms = 50;

    /// <summary>Most required mentions one brief may carry.</summary>
    public const int MaxRequiredMentions = 50;

    /// <summary>Largest accepted scene limit; a typo guard, not a target.</summary>
    public const int MaxScenesLimit = 200;

    private EpisodeBrief(
        string title,
        string premise,
        string? tone,
        EpisodeLength? length,
        IReadOnlyList<string> constraints,
        IReadOnlyList<CastMember> cast,
        IReadOnlyList<string> bannedTerms,
        IReadOnlyList<string> requiredMentions,
        int? maxScenes)
    {
        Title = title;
        Premise = premise;
        Tone = tone;
        Length = length;
        Constraints = constraints;
        Cast = cast;
        BannedTerms = bannedTerms;
        RequiredMentions = requiredMentions;
        MaxScenes = maxScenes;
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

    /// <summary>Cast in billing order; never <see langword="null"/>.</summary>
    public IReadOnlyList<CastMember> Cast { get; }

    /// <summary>Words and phrases the draft must not contain; linted.</summary>
    public IReadOnlyList<string> BannedTerms { get; }

    /// <summary>Words and phrases the draft must contain; linted.</summary>
    public IReadOnlyList<string> RequiredMentions { get; }

    /// <summary>Most scenes the draft may use, counted by <see cref="EpisodeFormat.SceneDivider"/>.</summary>
    public int? MaxScenes { get; }

    /// <summary>Creates a brief, or throws when any field is unusable.</summary>
    /// <exception cref="ArgumentException">A required field is blank or too long, a constraint is unusable, or a term is both banned and required.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Too many constraints, cast members or terms were supplied, or the scene limit is out of range.</exception>
    public static EpisodeBrief Create(
        string title,
        string premise,
        string? tone = null,
        EpisodeLength? length = null,
        IEnumerable<string>? constraints = null,
        IEnumerable<CastMember>? cast = null,
        IEnumerable<string>? bannedTerms = null,
        IEnumerable<string>? requiredMentions = null,
        int? maxScenes = null)
    {
        var banned = ValidateTerms(
            bannedTerms, nameof(bannedTerms), "Banned term", MaxBannedTerms);
        var required = ValidateTerms(
            requiredMentions, nameof(requiredMentions), "Required mention", MaxRequiredMentions);

        var overlap = required.FirstOrDefault(
            term => banned.Contains(term, StringComparer.OrdinalIgnoreCase));
        if (overlap is not null)
        {
            throw new ArgumentException(
                $"'{overlap}' cannot be both banned and required.", nameof(requiredMentions));
        }

        if (maxScenes is int scenes && (scenes < 1 || scenes > MaxScenesLimit))
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxScenes),
                scenes,
                $"MaxScenes must be between 1 and {MaxScenesLimit} when set.");
        }

        return new EpisodeBrief(
            TextValue.Required(title, nameof(title), "Title", TitleMaxLength),
            TextValue.Required(premise, nameof(premise), "Premise", PremiseMaxLength),
            TextValue.Optional(tone, nameof(tone), "Tone", ToneMaxLength),
            length,
            ValidateConstraints(constraints),
            ValidateCast(cast),
            banned,
            required,
            maxScenes);
    }

    private static IReadOnlyList<string> ValidateTerms(
        IEnumerable<string>? terms,
        string parameter,
        string label,
        int maxCount)
    {
        if (terms is null)
        {
            return Array.Empty<string>();
        }

        var items = terms.ToArray();
        if (items.Length > maxCount)
        {
            throw new ArgumentOutOfRangeException(
                parameter, items.Length, $"At most {maxCount} {label.ToLowerInvariant()} entries are accepted.");
        }

        var values = new List<string>(items.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < items.Length; index++)
        {
            var term = TextValue.Required(
                items[index], parameter, $"{label} {index + 1}", TermMaxLength);
            term = Regex.Replace(term, "\\s+", " ");

            if (seen.Add(term))
            {
                values.Add(term);
            }
        }

        return values.AsReadOnly();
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

    private static IReadOnlyList<CastMember> ValidateCast(IEnumerable<CastMember>? cast)
    {
        if (cast is null)
        {
            return Array.Empty<CastMember>();
        }

        var items = cast.ToArray();
        if (items.Length > MaxCastMembers)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cast), items.Length, $"At most {MaxCastMembers} cast members are accepted.");
        }

        if (items.Any(member => member is null))
        {
            throw new ArgumentException("Cast members cannot be null.", nameof(cast));
        }

        return Array.AsReadOnly(items);
    }
}
