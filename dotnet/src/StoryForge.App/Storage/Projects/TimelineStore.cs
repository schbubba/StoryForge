using System.Text;
using StoryForge.ShortDrama.Timeline;

namespace StoryForge.App.Storage.Projects;

/// <summary>A stored timeline and the files that identify it.</summary>
public sealed record StoredEpisodeTimeline(
    EpisodeTimeline Timeline,
    string Directory,
    string Path,
    string MarkdownPath,
    string HashPath,
    string Hash);

/// <summary>
/// Writes <c>assembly/&lt;record-id&gt;/timeline.json</c>, its Markdown summary
/// and its hash. The JSON is canonical, so identical timelines are byte-identical.
/// </summary>
public sealed class TimelineStore
{
    public const string DirectoryName = "assembly";
    public const string FileName = "timeline.json";
    public const string MarkdownFileName = "timeline.md";
    public const string HashFileName = "timeline.hash";

    private readonly string _projectDirectory;
    private readonly string _scopeId;

    public TimelineStore(string projectDirectory, string scopeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        if (scopeId.IndexOfAny(new[] { '/', '\\' }) >= 0 || scopeId is "." or "..")
        {
            throw new ArgumentException(
                "An assembly scope must be a single directory name.", nameof(scopeId));
        }

        _projectDirectory = projectDirectory;
        _scopeId = scopeId;
    }

    public string DirectoryPath => System.IO.Path.Combine(
        _projectDirectory, DirectoryName, _scopeId);

    public string Path => System.IO.Path.Combine(DirectoryPath, FileName);

    public string MarkdownPath => System.IO.Path.Combine(DirectoryPath, MarkdownFileName);

    public string HashPath => System.IO.Path.Combine(DirectoryPath, HashFileName);

    /// <summary>Writes the timeline and its summary atomically.</summary>
    public async Task<StoredEpisodeTimeline> SaveAsync(
        EpisodeTimeline timeline,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        Directory.CreateDirectory(DirectoryPath);
        var json = timeline.ToJson();
        var hash = timeline.Hash();
        await WriteAtomicallyAsync(Path, json, cancellationToken).ConfigureAwait(false);
        await WriteAtomicallyAsync(
                MarkdownPath, timeline.RenderMarkdown(), cancellationToken)
            .ConfigureAwait(false);
        await WriteAtomicallyAsync(HashPath, hash + "\n", cancellationToken)
            .ConfigureAwait(false);
        return new StoredEpisodeTimeline(
            timeline, DirectoryPath, Path, MarkdownPath, HashPath, hash);
    }

    /// <summary>Reads the stored timeline and verifies its hash.</summary>
    /// <exception cref="InvalidDataException">The timeline is missing or edited.</exception>
    public async Task<StoredEpisodeTimeline> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            throw new InvalidDataException(
                $"Outline '{_scopeId}' has no timeline; run 'episode assemble --out' first.");
        }

        var json = await File.ReadAllTextAsync(Path, cancellationToken).ConfigureAwait(false);
        EpisodeTimeline timeline;
        try
        {
            timeline = System.Text.Json.JsonSerializer.Deserialize<EpisodeTimeline>(
                    json,
                    new System.Text.Json.JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    })
                ?? throw new InvalidDataException($"Timeline '{Path}' is empty.");
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new InvalidDataException(
                $"Timeline '{Path}' is not valid JSON.", exception);
        }

        if (!string.Equals(json, timeline.ToJson(), StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Timeline '{Path}' is not in canonical form; regenerate it "
                + "instead of editing by hand.");
        }

        var hash = timeline.Hash();
        if (File.Exists(HashPath))
        {
            var storedHash = (await File.ReadAllTextAsync(HashPath, cancellationToken)
                    .ConfigureAwait(false))
                .Trim();
            if (!string.Equals(hash, storedHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Timeline '{Path}' does not match its stored hash; "
                    + "regenerate it instead of editing by hand.");
            }
        }

        return new StoredEpisodeTimeline(
            timeline, DirectoryPath, Path, MarkdownPath, HashPath, hash);
    }

    private static async Task WriteAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(
                temporary,
                content,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }
}
