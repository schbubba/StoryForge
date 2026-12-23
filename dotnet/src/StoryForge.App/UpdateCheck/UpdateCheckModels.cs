using System.Text.Json.Serialization;

namespace StoryForge.App.UpdateCheck;

/// <summary>A safe failure from an update check. The message contains no key material.</summary>
internal sealed class UpdateCheckException : Exception
{
    public UpdateCheckException(string message)
        : base(message)
    {
    }
}

internal sealed record UpdateArtifactMetadata(
    [property: JsonPropertyName("runtime")] string? Runtime,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("sha256")] string? Sha256);

internal sealed record UpdateMetadataDocument(
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("channel")] string? Channel,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset? PublishedAt,
    [property: JsonPropertyName("artifacts")] IReadOnlyList<UpdateArtifactMetadata>? Artifacts);

/// <summary>Result of one successful signed-metadata update check.</summary>
public sealed record UpdateCheckResult(
    string CurrentVersion,
    string LatestVersion,
    string Channel,
    bool UpdateAvailable,
    DateTimeOffset? PublishedAt,
    bool MetadataVerified,
    bool ArtifactVerified,
    string? ArtifactSha256);
