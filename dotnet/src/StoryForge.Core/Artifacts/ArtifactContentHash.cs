using System.Security.Cryptography;
using System.Text;

namespace StoryForge.Core.Artifacts;

/// <summary>Content hash used to identify one stored artifact version.</summary>
public static class ArtifactContentHash
{
    /// <summary>SHA-256 of the UTF-8 text, lowercase hex.</summary>
    public static string OfText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))
            .ToLowerInvariant();
    }
}
