using System.Globalization;
using System.Text;

namespace StoryForge.Calendar;

/// <summary>
/// RFC 5545 text escaping, UTF-8 octet folding and CRLF line joining for the
/// iCalendar subset. Folding never splits a UTF-8 sequence or a surrogate pair.
/// </summary>
public static class ICalendarText
{
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var normalized = value
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var builder = new StringBuilder(normalized.Length + 8);
        foreach (var rune in normalized.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case ';':
                    builder.Append("\\;");
                    break;
                case ',':
                    builder.Append("\\,");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                default:
                    if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control
                        || rune.Value is 0x2028 or 0x2029)
                    {
                        continue;
                    }

                    builder.Append(rune.ToString());
                    break;
            }
        }

        return builder.ToString();
    }

    public static string FoldLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Contains('\r', StringComparison.Ordinal)
            || line.Contains('\n', StringComparison.Ordinal))
        {
            throw new CalendarValidationException(
                "An iCalendar content line must not contain raw line endings.");
        }

        if (line.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(line.Length + 8);
        var octetsOnLine = 0;
        Span<byte> buffer = stackalloc byte[4];
        foreach (var rune in line.EnumerateRunes())
        {
            var byteCount = rune.EncodeToUtf8(buffer);
            if (octetsOnLine + byteCount > CalendarLimits.MaxFoldOctets)
            {
                builder.Append("\r\n ");
                octetsOnLine = 1;
            }

            builder.Append(rune.ToString());
            octetsOnLine += byteCount;
        }

        return builder.ToString();
    }

    public static string FoldLines(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            if (line is null)
            {
                throw new ArgumentException("Content lines must not contain null entries.", nameof(lines));
            }

            builder.Append(FoldLine(line));
            builder.Append("\r\n");
        }

        return builder.ToString();
    }
}
