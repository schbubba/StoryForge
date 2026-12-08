using System.Globalization;

namespace StoryForge.App.Storage;

/// <summary>
/// Bounds the text the app will hold for one artifact. A larger file is refused
/// before it is read, so a diff, export or review cannot load it into memory
/// first and decide afterwards.
/// </summary>
public static class ArtifactTextLimit
{
    /// <summary>Largest artifact text file read, in bytes (4 MiB).</summary>
    public const long MaxBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Throws when the file is above <see cref="MaxBytes"/>, before any read.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is too large.</exception>
    public static void EnsureFileSize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var length = new FileInfo(path).Length;
        if (length <= MaxBytes)
        {
            return;
        }

        throw new InvalidDataException(
            $"Artifact text is too large: '{Path.GetFileName(path)}' is "
            + $"{Number(length)} bytes; the limit is {Number(MaxBytes)}.");
    }

    private static string Number(long value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);
}
