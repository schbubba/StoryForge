using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace CronusFlow.HostedData.Secrets;

/// <summary>Key ring and limits for the hosted secret manager.</summary>
public sealed class HostedSecretManagerOptions
{
    private static readonly Regex KeyIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly Dictionary<string, byte[]> _keys;

    public HostedSecretManagerOptions(
        string currentKeyId,
        IReadOnlyDictionary<string, byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (string.IsNullOrWhiteSpace(currentKeyId) || !KeyIdPattern.IsMatch(currentKeyId))
        {
            throw new ArgumentException("A bounded current key id is required.", nameof(currentKeyId));
        }

        if (keys.Count == 0)
        {
            throw new ArgumentException("At least one encryption key is required.", nameof(keys));
        }

        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var pair in keys)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || !KeyIdPattern.IsMatch(pair.Key))
            {
                throw new ArgumentException("Every key id must be a bounded identifier.", nameof(keys));
            }

            if (pair.Value is null || pair.Value.Length is not (16 or 24 or 32))
            {
                throw new ArgumentException(
                    "Every hosted secret key must be 16, 24 or 32 bytes.",
                    nameof(keys));
            }

            _keys[pair.Key] = pair.Value.ToArray();
        }

        if (!_keys.ContainsKey(currentKeyId))
        {
            throw new ArgumentException("The current key id must exist in the key ring.", nameof(currentKeyId));
        }

        CurrentKeyId = currentKeyId;
    }

    public string CurrentKeyId { get; }

    public int MaxValueBytes { get; init; } = 64 * 1024;

    internal byte[] RequireKey(string keyId)
    {
        if (!_keys.TryGetValue(keyId, out var key))
        {
            throw new HostedDataException(
                "The hosted secret encryption key is not available.",
                "secret_key_unavailable");
        }

        return key;
    }
}

internal sealed record HostedSecretCiphertext(
    string KeyId,
    byte[] Nonce,
    byte[] Tag,
    byte[] Ciphertext)
{
    public const int NonceSize = 12;
    public const int TagSize = 16;
}

internal static class HostedSecretProtector
{
    public static HostedSecretCiphertext Encrypt(
        HostedSecretManagerOptions options,
        string organizationId,
        string secretName,
        int version,
        byte[] plaintext)
    {
        var key = options.RequireKey(options.CurrentKeyId);
        var nonce = RandomNumberGenerator.GetBytes(HostedSecretCiphertext.NonceSize);
        var tag = new byte[HostedSecretCiphertext.TagSize];
        var ciphertext = new byte[plaintext.Length];
        using var aes = new AesGcm(key, HostedSecretCiphertext.TagSize);
        aes.Encrypt(
            nonce,
            plaintext,
            ciphertext,
            tag,
            AssociatedData(organizationId, secretName, version));
        return new HostedSecretCiphertext(options.CurrentKeyId, nonce, tag, ciphertext);
    }

    public static byte[] Decrypt(
        HostedSecretManagerOptions options,
        string organizationId,
        string secretName,
        int version,
        HostedSecretCiphertext encrypted)
    {
        var key = options.RequireKey(encrypted.KeyId);
        var plaintext = new byte[encrypted.Ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, HostedSecretCiphertext.TagSize);
            aes.Decrypt(
                encrypted.Nonce,
                encrypted.Ciphertext,
                encrypted.Tag,
                plaintext,
                AssociatedData(organizationId, secretName, version));
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new HostedDataException(
                "The hosted secret could not be decrypted or failed integrity verification.",
                "secret_integrity_failed");
        }
        catch (ArgumentException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new HostedDataException(
                "The hosted secret could not be decrypted or failed integrity verification.",
                "secret_integrity_failed");
        }
    }

    private static byte[] AssociatedData(string organizationId, string secretName, int version) =>
        Encoding.UTF8.GetBytes($"{organizationId}\n{secretName}\n{version}");
}
