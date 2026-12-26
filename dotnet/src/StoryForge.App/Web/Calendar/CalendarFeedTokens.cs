using System.Security.Cryptography;
using System.Text;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Capability feed tokens: a public selector plus a 256-bit URL-safe secret.
/// Only the selector and the SHA-256 hash of the secret are stored.
/// </summary>
internal static class CalendarFeedTokens
{
    private const int SelectorBytes = 12;
    private const int SecretBytes = 32;
    private const int MaxTokenLength = 192;

    public static (string Selector, string Secret, string Token, string Hash) Generate()
    {
        // The selector is also stored in a safe-identifier column, so use hex
        // characters only. The secret stays full-base64url (256 bits).
        var selector = Convert.ToHexString(RandomNumberGenerator.GetBytes(SelectorBytes))
            .ToLowerInvariant();
        var secret = Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));
        return (selector, secret, $"{selector}.{secret}", HashSecret(secret));
    }

    public static string HashSecret(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)))
            .ToLowerInvariant();
    }

    public static bool TryParse(string? token, out string selector, out string secret)
    {
        selector = string.Empty;
        secret = string.Empty;
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxTokenLength)
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 2
            || parts[0].Length is < 8 or > 64
            || parts[1].Length is < 32 or > 128
            || !parts[0].All(char.IsAsciiHexDigitLower)
            || !IsBase64Url(parts[1]))
        {
            return false;
        }

        selector = parts[0];
        secret = parts[1];
        return true;
    }

    public static bool VerifyHash(string secret, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        byte[] expected;
        try
        {
            expected = Convert.FromHexString(storedHash.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return expected.Length == actual.Length
            && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static bool IsBase64Url(string value) =>
        value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
