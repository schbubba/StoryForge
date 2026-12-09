using System.Text.RegularExpressions;

namespace StoryForge.Core.Common;

/// <summary>
/// Renders stored text into a line-oriented prompt.
/// </summary>
/// <remarks>
/// Stored values keep their form; only the rendered prompt is flattened. A line
/// break or control character in a stored field would forge a line the template
/// never produced, so a renderer that puts a value on a labelled line sends it
/// through <see cref="Inline"/> first.
/// </remarks>
internal static class PromptText
{
    private static readonly Regex InlinePattern = new(
        @"(?:[\u0000-\u001F\u007F-\u009F]|[^\S ])+",
        RegexOptions.Compiled);

    /// <summary>
    /// Renders one stored value on a single line, with runs of control or
    /// non-space whitespace replaced by one space.
    /// </summary>
    internal static string Inline(string value) =>
        InlinePattern.Replace(value, " ").Trim();
}
