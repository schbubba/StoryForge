using System.Text.RegularExpressions;

namespace StoryForge.Core.Common;

/// <summary>Whole-word matching for names, places, props and glossary terms.</summary>
/// <remarks>
/// A term matches only when it stands alone, so a character named 'Art' does not
/// match 'apart' and a location named 'Home' does not match 'homework'. Word
/// characters are letters and digits.
/// </remarks>
internal static class TermMatch
{
    private const RegexOptions Options =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static bool Contains(string text, string term)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(term);

        return term.Length != 0 && Regex.IsMatch(text, Pattern(term), Options);
    }

    internal static int Count(string text, string term)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(term);

        return term.Length == 0 ? 0 : Regex.Matches(text, Pattern(term), Options).Count;
    }

    internal static int Index(string text, string term)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(term);

        if (term.Length == 0)
        {
            return -1;
        }

        var match = Regex.Match(text, Pattern(term), Options);
        return match.Success ? match.Index : -1;
    }

    private static string Pattern(string term) =>
        $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(term)}(?![\p{{L}}\p{{N}}])";
}
