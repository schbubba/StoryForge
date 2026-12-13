using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace StoryForge.Conductor.Workflows;

/// <summary>
/// A content hash of one package directory. The hash covers every file below
/// the package root, in ordinal path order, so two unchanged packages hash the
/// same and an edit to any file changes the hash.
/// </summary>
public static class PackageContentHash
{
    /// <summary>SHA-256 of the package files, lowercase hex.</summary>
    /// <exception cref="IOException">The package is missing or a file cannot be read.</exception>
    public static string Compute(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        var root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(root))
        {
            throw new IOException($"Package directory '{rootDirectory}' was not found.");
        }

        var files = Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => (
                Path: path,
                Relative: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .OrderBy(item => item.Relative, StringComparer.Ordinal)
            .ToArray();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[8];
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file.Path);
            hash.AppendData(Encoding.UTF8.GetBytes(file.Relative));
            hash.AppendData([0]);
            BinaryPrimitives.WriteInt64LittleEndian(length, bytes.LongLength);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
