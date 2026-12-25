using System.Globalization;
using System.Text;

namespace StoryForge.Reporting.Renderers;

/// <summary>
/// Normalizes Chromium's run-dependent PDF metadata dates to the report AsOf
/// timestamp without changing byte offsets or document content. Chromium emits
/// CreationDate and ModDate with a fixed literal length, so normalized output is
/// byte-identical for the same model, template, renderer and pinned build.
/// </summary>
internal static class PdfMetadataNormalizer
{
    public static byte[] Normalize(byte[] bytes, DateTimeOffset timestamp)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var stamp = FormatDate(timestamp.ToUniversalTime());
        var changed = false;
        foreach (var key in new[] { "/CreationDate", "/ModDate" })
        {
            var index = 0;
            while ((index = text.IndexOf(key, index, StringComparison.Ordinal)) >= 0)
            {
                var cursor = index + key.Length;
                while (cursor < text.Length && char.IsWhiteSpace(text[cursor]))
                {
                    cursor++;
                }

                if (cursor >= text.Length || text[cursor] != '(')
                {
                    index += key.Length;
                    continue;
                }

                var start = cursor + 1;
                var depth = 1;
                var current = start;
                while (current < text.Length && depth > 0)
                {
                    if (text[current] == '\\')
                    {
                        current += 2;
                        continue;
                    }

                    if (text[current] == '(')
                    {
                        depth++;
                    }
                    else if (text[current] == ')')
                    {
                        depth--;
                    }

                    current++;
                }

                if (depth != 0)
                {
                    throw new ReportingValidationException(
                        "The PDF renderer produced invalid metadata.",
                        ReportingErrorCodes.RendererFailed);
                }

                var length = current - 1 - start;
                var original = text.Substring(start, length);
                var replacement = FitDate(original, stamp);
                if (replacement != original)
                {
                    text = text[..start] + replacement + text[(start + length)..];
                    changed = true;
                }

                index = start + replacement.Length + 1;
            }
        }

        return changed ? Encoding.Latin1.GetBytes(text) : bytes;
    }

    private static string FormatDate(DateTimeOffset utc) =>
        "D:" + utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "+00'00'";

    private static string FitDate(string original, string stamp)
    {
        if (original.Length <= 16)
        {
            return stamp[..Math.Min(original.Length, stamp.Length)]
                .PadRight(original.Length, '0');
        }

        var baseDate = stamp[..16];
        var suffixLength = original.Length - baseDate.Length;
        if (suffixLength == 7)
        {
            return baseDate + "+00'00'";
        }

        if (suffixLength == 1 && original.EndsWith('Z'))
        {
            return baseDate + "Z";
        }

        // Preserve the literal length so cross-reference byte offsets stay valid.
        return baseDate + new string('0', suffixLength);
    }
}
