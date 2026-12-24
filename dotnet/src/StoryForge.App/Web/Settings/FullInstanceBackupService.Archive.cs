using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace StoryForge.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    private const string ArchiveMagic = "SFRGFBK1";
    private const int ArchiveHeaderVersion = 1;
    private const int KdfIterations = 310_000;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int KeyBytes = 32;
    private const int HeaderLength = 8 + 4 + 4 + SaltBytes + NonceBytes;

    internal static byte[] EncryptArchive(byte[] payload, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(passphrase);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var header = BuildHeader(ArchiveHeaderVersion, KdfIterations, salt, nonce);
        var key = DeriveKey(passphrase, salt, KdfIterations);
        try
        {
            var ciphertext = new byte[payload.Length];
            var tag = new byte[TagBytes];
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, payload, ciphertext, tag, header);
            var output = new byte[HeaderLength + ciphertext.Length + TagBytes];
            header.CopyTo(output, 0);
            ciphertext.CopyTo(output, HeaderLength);
            tag.CopyTo(output, HeaderLength + ciphertext.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static byte[] DecryptArchive(byte[] archive, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(passphrase);
        if (archive.Length < HeaderLength + TagBytes + 1)
        {
            throw new InvalidDataException(
                "The backup archive is truncated or not a full-instance backup.");
        }

        if (!archive.AsSpan(0, 8).SequenceEqual(Encoding.ASCII.GetBytes(ArchiveMagic)))
        {
            throw new InvalidDataException(
                "The file is not a StoryForge full-instance backup.");
        }

        var version = BinaryPrimitives.ReadInt32BigEndian(archive.AsSpan(8, 4));
        if (version != ArchiveHeaderVersion)
        {
            throw new InvalidDataException(
                $"The full-instance backup version {version} is not supported.");
        }

        var iterations = BinaryPrimitives.ReadInt32BigEndian(archive.AsSpan(12, 4));
        if (iterations is < 10_000 or > 2_000_000)
        {
            throw new InvalidDataException(
                "The backup archive has an unsupported key derivation setting.");
        }

        var salt = archive.AsSpan(16, SaltBytes).ToArray();
        var nonce = archive.AsSpan(16 + SaltBytes, NonceBytes).ToArray();
        var header = archive.AsSpan(0, HeaderLength).ToArray();
        var ciphertextLength = archive.Length - HeaderLength - TagBytes;
        var ciphertext = archive.AsSpan(HeaderLength, ciphertextLength).ToArray();
        var tag = archive.AsSpan(HeaderLength + ciphertextLength, TagBytes).ToArray();
        var plaintext = new byte[ciphertextLength];
        var key = DeriveKey(passphrase, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, header);
            return plaintext;
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException(
                "The backup passphrase is wrong or the archive was modified.",
                exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] BuildHeader(
        int version,
        int iterations,
        byte[] salt,
        byte[] nonce)
    {
        var header = new byte[HeaderLength];
        Encoding.ASCII.GetBytes(ArchiveMagic).CopyTo(header, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8, 4), version);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12, 4), iterations);
        salt.CopyTo(header, 16);
        nonce.CopyTo(header, 16 + SaltBytes);
        return header;
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
    {
        var bytes = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                bytes,
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                KeyBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
