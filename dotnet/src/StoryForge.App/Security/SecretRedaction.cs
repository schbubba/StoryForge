using System.Text.RegularExpressions;

namespace StoryForge.App.Security;

/// <summary>
/// Removes secrets from log and diagnostic text. The host log file runs it
/// before a line is stored; the diagnostics bundle runs it again as a second
/// layer.
/// </summary>
internal static partial class SecretRedaction
{
    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        text = SetupTokenPattern().Replace(text, "setup token: ***");
        text = ProviderKeyPattern().Replace(text, "sk-***");
        text = HostTokenPattern().Replace(text, "sf_***");
        text = SecretFieldPattern().Replace(
            text,
            match => "\"" + match.Groups["name"].Value + "\": \"***\"");
        text = AuthorizationPattern().Replace(text, "Authorization: ***");
        text = BearerPattern().Replace(text, "Bearer ***");
        text = SensitiveQueryPattern().Replace(
            text,
            match => match.Groups["prefix"].Value + "***");
        text = CookieHeaderPattern().Replace(text, "Cookie: ***");
        return CookiePattern().Replace(
            text,
            match => match.Groups["name"].Value + "=***");
    }

    [GeneratedRegex(@"(?i)setup[\s_-]*token\s*[:=]\s*\S+", RegexOptions.CultureInvariant)]
    private static partial Regex SetupTokenPattern();

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderKeyPattern();

    [GeneratedRegex(@"sf_[A-Za-z0-9_\-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex HostTokenPattern();

    [GeneratedRegex(
        @"""\s*(?<name>api_key|apiKey|token|access_token|accessToken|password|secret|setup_token|setupToken|authorization|cookie)\s*""\s*:\s*""[^""]*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretFieldPattern();

    [GeneratedRegex(
        @"(?i)\bAuthorization\s*[:=]\s*(?:[A-Za-z]+\s+)?[^\r\n,;""'}\s]+",
        RegexOptions.CultureInvariant)]
    private static partial Regex AuthorizationPattern();

    [GeneratedRegex(
        @"Bearer\s+[A-Za-z0-9._~+/=\-]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    // A pairing code or setup token can travel in the query string, and
    // request logging records the full URL.
    [GeneratedRegex(
        @"(?<prefix>[?&](?:code|token|access_token|accessToken|api_key|apiKey|secret|password|setup_token|setupToken)=)[^&\s""']+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveQueryPattern();

    [GeneratedRegex(@"(?i)\bCookie\s*[:=]\s*[^\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex CookieHeaderPattern();

    [GeneratedRegex(
        @"(?<name>sf_session|sf_csrf)=[^;\s""]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CookiePattern();
}
