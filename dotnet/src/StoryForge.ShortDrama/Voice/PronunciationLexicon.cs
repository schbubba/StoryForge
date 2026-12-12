using System.Text;
using System.Text.RegularExpressions;
using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Voice;

/// <summary>One project pronunciation: a term and how it should sound when spoken.</summary>
public sealed record LexiconEntry
{
    /// <summary>Word or phrase to replace, matched case-insensitively.</summary>
    public required string Term { get; init; }

    /// <summary>Phonetic spelling passed to the voice engine.</summary>
    public required string Replacement { get; init; }
}

/// <summary>
/// A deterministic pronunciation lexicon. The longest matching term wins, so
/// "Judge Holloway" is replaced before "Holloway", and matching is
/// case-insensitive but the replacement is used exactly as stored.
/// </summary>
public sealed record PronunciationLexicon
{
    /// <summary>Largest accepted number of entries.</summary>
    public const int MaxEntries = 500;

    /// <summary>One entry per term, stored in stable term order.</summary>
    public IReadOnlyList<LexiconEntry> Entries { get; init; } = Array.Empty<LexiconEntry>();

    /// <summary>Creates a validated lexicon.</summary>
    /// <exception cref="InvalidDataException">An entry is unusable or a term repeats.</exception>
    public static PronunciationLexicon Create(IEnumerable<LexiconEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var ordered = entries
            .Select(Validate)
            .OrderBy(entry => entry.Term, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Term, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length > MaxEntries)
        {
            throw new InvalidDataException(
                $"A lexicon holds at most {MaxEntries} entries; it has {ordered.Length}.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ordered)
        {
            if (!seen.Add(entry.Term))
            {
                throw new InvalidDataException(
                    $"The lexicon names '{entry.Term}' more than once.");
            }
        }

        return new PronunciationLexicon { Entries = ordered };
    }

    /// <summary>Applies every entry to <paramref name="text"/> in one pass.</summary>
    public string Apply(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Entries.Count == 0 || text.Length == 0)
        {
            return text;
        }

        // Longest term first so a phrase is not split by one of its words, and
        // word boundaries so "Holloway" does not match inside another word.
        var pattern = string.Join(
            "|",
            Entries
                .OrderByDescending(entry => entry.Term.Length)
                .ThenBy(entry => entry.Term, StringComparer.Ordinal)
                .Select(entry => Regex.Escape(entry.Term)));
        var replacement = Entries.ToDictionary(
            entry => entry.Term, entry => entry.Replacement, StringComparer.OrdinalIgnoreCase);

        return Regex.Replace(
            text,
            $@"(?<![\p{{L}}\p{{N}}])(?:{pattern})(?![\p{{L}}\p{{N}}])",
            match => replacement.TryGetValue(match.Value, out var value) ? value : match.Value,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>Canonical text hashed into each line's cache key and provenance.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder();
        foreach (var entry in Entries
            .OrderBy(item => item.Term, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Term, StringComparer.Ordinal))
        {
            text.Append("entry\t").Append(entry.Term).Append('\t')
                .Append(entry.Replacement).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>SHA-256 of <see cref="CanonicalText"/>.</summary>
    public string Hash() => ArtifactContentHash.OfText(CanonicalText());

    private static LexiconEntry Validate(LexiconEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Term) || entry.Term.Length > 200)
        {
            throw new InvalidDataException("A lexicon entry needs a term of 1-200 characters.");
        }

        if (string.IsNullOrWhiteSpace(entry.Replacement) || entry.Replacement.Length > 200)
        {
            throw new InvalidDataException(
                $"Lexicon entry '{entry.Term}' needs a replacement of 1-200 characters.");
        }

        return entry with { Term = entry.Term.Trim(), Replacement = entry.Replacement.Trim() };
    }
}
