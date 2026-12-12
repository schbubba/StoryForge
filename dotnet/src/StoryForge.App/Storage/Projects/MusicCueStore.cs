using System.Text.Json;
using StoryForge.ShortDrama.Music;

namespace StoryForge.App.Storage.Projects;

/// <summary>One cue's stored result, including the provenance it was made with.</summary>
public sealed record MusicCueRecord
{
    public required string CueId { get; init; }

    public required string SceneId { get; init; }

    public required string Status { get; init; }

    /// <summary>The cue-sheet hash this result was rendered from.</summary>
    public required string SheetHash { get; init; }

    public string? Engine { get; init; }

    public string? ModelId { get; init; }

    public string? Licence { get; init; }

    /// <summary>The exact seed sent to the engine, so the result is reproducible.</summary>
    public int Seed { get; init; }

    public double? DurationSeconds { get; init; }

    public string? MediaId { get; init; }

    public string? Path { get; init; }

    public string? Error { get; init; }
}

/// <summary>A stored cue sheet and its rendered results.</summary>
public sealed record StoredCueSheet(CueSheet Sheet, string Hash, string Path);

/// <summary>
/// A stored set of cue results and the sheet hash they belong to. Results from
/// another sheet version are reported as stale instead of being presented as
/// current.
/// </summary>
public sealed record StoredMusicResults(
    IReadOnlyList<MusicCueRecord> Cues,
    string Path,
    string? SheetHash,
    bool Stale);

/// <summary>
/// Stores the deterministic cue sheet and the per-cue results for one outline
/// record under <c>music/&lt;record-id&gt;/</c>. Each episode has its own sheet and
/// results, so planning another episode cannot overwrite this one. Saving one
/// cue replaces only that cue's record.
/// </summary>
public sealed class MusicCueStore
{
    public const string DirectoryName = "music";
    public const string SheetFileName = "cue-sheet.json";
    public const string SheetMarkdownFileName = "cue-sheet.md";
    public const string ResultsFileName = "cues.json";
    public const int SchemaVersion = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;
    private readonly string _scopeId;

    public MusicCueStore(string projectDirectory, string scopeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        if (scopeId.IndexOfAny(new[] { '/', '\\' }) >= 0
            || scopeId is "." or "..")
        {
            throw new ArgumentException(
                "A music scope must be a single directory name.", nameof(scopeId));
        }

        _projectDirectory = projectDirectory;
        _scopeId = scopeId;
    }

    public string DirectoryPath => System.IO.Path.Combine(
        _projectDirectory, DirectoryName, _scopeId);

    public string SheetPath => System.IO.Path.Combine(DirectoryPath, SheetFileName);

    public string ResultsPath => System.IO.Path.Combine(DirectoryPath, ResultsFileName);

    /// <summary>Writes the cue sheet and its Markdown rendering.</summary>
    public async Task<StoredCueSheet> SaveSheetAsync(
        CueSheet sheet,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        Directory.CreateDirectory(DirectoryPath);

        var hash = sheet.Hash();
        var document = new StoredSheetDocument(
            SchemaVersion,
            hash,
            sheet.ScenePlanHash,
            sheet.Cues,
            sheet.SilentSceneIds);
        await WriteAtomicallyAsync(
                SheetPath,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteAtomicallyAsync(
                System.IO.Path.Combine(DirectoryPath, SheetMarkdownFileName),
                sheet.RenderMarkdown(),
                cancellationToken)
            .ConfigureAwait(false);
        return new StoredCueSheet(sheet, hash, SheetPath);
    }

    /// <summary>Loads and verifies the cue sheet.</summary>
    /// <exception cref="InvalidDataException">The sheet is missing, malformed or edited.</exception>
    public async Task<StoredCueSheet> LoadSheetAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(SheetPath))
        {
            throw new InvalidDataException(
                $"Outline '{_scopeId}' has no cue sheet; run 'music plan' first.");
        }

        StoredSheetDocument document;
        try
        {
            document = JsonSerializer.Deserialize<StoredSheetDocument>(
                    await File.ReadAllTextAsync(SheetPath, cancellationToken).ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Cue sheet '{SheetPath}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Cue sheet '{SheetPath}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Cue sheet '{SheetPath}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        var sheet = new CueSheet
        {
            ScenePlanHash = document.ScenePlanHash,
            Cues = document.Cues ?? throw new InvalidDataException(
                $"Cue sheet '{SheetPath}' has no cues."),
            SilentSceneIds = document.SilentSceneIds ?? Array.Empty<string>(),
        };
        var hash = sheet.Hash();
        if (!string.Equals(hash, document.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Cue sheet '{SheetPath}' does not match its stored hash; edit it with "
                + "'music plan' instead of by hand.");
        }

        return new StoredCueSheet(sheet, hash, SheetPath);
    }

    /// <summary>
    /// Loads the cue results for this scope. When <paramref name="currentSheetHash"/>
    /// is given, results rendered from another sheet are marked stale.
    /// </summary>
    public async Task<StoredMusicResults> LoadResultsAsync(
        string? currentSheetHash = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ResultsPath))
        {
            return new StoredMusicResults(
                Array.Empty<MusicCueRecord>(), ResultsPath, null, Stale: false);
        }

        ResultsDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ResultsDocument>(
                    await File.ReadAllTextAsync(ResultsPath, cancellationToken)
                        .ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Music results '{ResultsPath}' are empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Music results '{ResultsPath}' are not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Music results '{ResultsPath}' have schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        var stale = currentSheetHash is not null
            && !string.Equals(document.SheetHash, currentSheetHash, StringComparison.Ordinal);
        return new StoredMusicResults(
            document.Cues ?? Array.Empty<MusicCueRecord>(),
            ResultsPath,
            document.SheetHash,
            stale);
    }

    /// <summary>Writes every cue result for one sheet, ordered by cue id.</summary>
    public async Task<StoredMusicResults> SaveResultsAsync(
        string sheetHash,
        IEnumerable<MusicCueRecord> cues,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sheetHash);
        ArgumentNullException.ThrowIfNull(cues);
        Directory.CreateDirectory(DirectoryPath);
        var ordered = cues
            .Select(cue => cue with { SheetHash = sheetHash })
            .OrderBy(cue => cue.CueId, StringComparer.Ordinal)
            .ToArray();
        var document = new ResultsDocument(SchemaVersion, sheetHash, ordered);
        await WriteAtomicallyAsync(
                ResultsPath,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        return new StoredMusicResults(ordered, ResultsPath, sheetHash, Stale: false);
    }

    private static async Task WriteAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(temporary, content, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record StoredSheetDocument(
        int SchemaVersion,
        string Hash,
        string ScenePlanHash,
        IReadOnlyList<MusicCue>? Cues,
        IReadOnlyList<string>? SilentSceneIds);

    private sealed record ResultsDocument(
        int SchemaVersion,
        string SheetHash,
        IReadOnlyList<MusicCueRecord>? Cues);
}
