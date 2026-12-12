using System.Globalization;
using System.Text.Json;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Tools;

namespace StoryForge.App.Storage.Projects;

/// <summary>A tool result that has been written, before or after graph recording.</summary>
public sealed record StoredToolResult(
    string ResultId,
    string Path,
    string ContentHash,
    StoryToolResult Result);

/// <summary>
/// Append-only storage for tool results. Each result is one immutable JSON file
/// under <c>tools/</c>, never rewritten after it is created.
/// </summary>
public sealed class ToolResultStore
{
    /// <summary>Directory under a project that holds tool results.</summary>
    public const string DirectoryName = "tools";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly TimeProvider _clock;

    public ToolResultStore(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>Serializes a result exactly as the result file stores it.</summary>
    public static string Serialize(StoryToolResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        result.Validate();
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    public async Task<StoredToolResult> WriteAsync(
        string projectDirectory,
        StoryToolResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(result);
        result.Validate();

        var directory = System.IO.Path.Combine(projectDirectory, DirectoryName);
        System.IO.Directory.CreateDirectory(directory);

        var timestamp = _clock.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var resultId = $"tool-{timestamp}-{Guid.NewGuid():N}";
        var path = System.IO.Path.Combine(directory, $"{resultId}.json");
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        var json = Serialize(result);
        await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: false);

        return new StoredToolResult(
            resultId,
            path,
            ArtifactContentHash.OfText(json),
            result);
    }
}
