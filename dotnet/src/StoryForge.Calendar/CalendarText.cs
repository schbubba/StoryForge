using System.Text.RegularExpressions;

namespace StoryForge.Calendar;

internal static partial class CalendarText
{
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdPattern();

    [GeneratedRegex("</?[A-Za-z!?][^>]*>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTagPattern();

    public static string RequireId(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)
            || text.Length > CalendarLimits.MaxIdLength
            || !SafeIdPattern().IsMatch(text))
        {
            throw Invalid($"{parameter} must be a safe identifier of at most {CalendarLimits.MaxIdLength} characters.");
        }

        return text;
    }

    public static string RequireSingleLineText(
        string? value,
        string parameter,
        int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw Invalid($"{parameter} is required.");
        }

        if (text.Length > maxLength)
        {
            throw Invalid($"{parameter} must be at most {maxLength} characters.");
        }

        ValidateCharacters(text, parameter, allowNewlines: false);
        if (ContainsHtml(text))
        {
            throw Invalid($"{parameter} must not contain HTML or script content.");
        }

        return text;
    }

    public static string? OptionalPlainText(
        string? value,
        string parameter,
        int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = NormalizeNewlines(value).Trim();
        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.Length > maxLength)
        {
            throw Invalid($"{parameter} must be at most {maxLength} characters.");
        }

        ValidateCharacters(normalized, parameter, allowNewlines: true);
        if (ContainsHtml(normalized))
        {
            throw Invalid($"{parameter} must not contain HTML or script content.");
        }

        return normalized;
    }

    public static string? OptionalMeetingUrl(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > CalendarLimits.MaxMeetingUrlLength)
        {
            throw Invalid(
                $"meetingUrl must be at most {CalendarLimits.MaxMeetingUrlLength} characters.");
        }

        ValidateCharacters(text, "meetingUrl", allowNewlines: false);
        if (text.Any(char.IsWhiteSpace)
            || text.Contains('<', StringComparison.Ordinal)
            || text.Contains('>', StringComparison.Ordinal)
            || ContainsHtml(text))
        {
            throw Invalid("meetingUrl must not contain HTML or unsafe characters.");
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw Invalid("meetingUrl must be an absolute HTTPS URL without user information.");
        }

        var canonical = uri.AbsoluteUri;
        if (canonical.Length > CalendarLimits.MaxMeetingUrlLength
            || ContainsHtml(canonical))
        {
            throw Invalid("meetingUrl is not a valid bounded HTTPS URL.");
        }

        return canonical;
    }

    public static bool ContainsHtml(string value) =>
        HtmlTagPattern().IsMatch(value)
        || value.Contains("<script", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeNewlines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

    private static void ValidateCharacters(
        string value,
        string parameter,
        bool allowNewlines)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    throw Invalid($"{parameter} must contain valid Unicode.");
                }

                index++;
                continue;
            }

            if (char.IsLowSurrogate(character))
            {
                throw Invalid($"{parameter} must contain valid Unicode.");
            }

            if (character == '\0')
            {
                throw Invalid($"{parameter} must not contain NUL characters.");
            }

            if (character == '\n')
            {
                if (!allowNewlines)
                {
                    throw Invalid($"{parameter} must not contain control characters.");
                }

                continue;
            }

            if (char.IsControl(character)
                || character is '\u2028' or '\u2029')
            {
                throw Invalid($"{parameter} must not contain control characters.");
            }
        }
    }

    private static CalendarValidationException Invalid(string message) => new(message);
}
