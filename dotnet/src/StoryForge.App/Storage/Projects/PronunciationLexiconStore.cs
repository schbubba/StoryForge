using System.Text.Json;
using StoryForge.ShortDrama.Voice;

namespace StoryForge.App.Storage.Projects;

/// <summary>A loaded lexicon and the files that hold it.</summary>
public sealed record StoredPronunciationLexicon(
    PronunciationLexicon Lexicon,
    string Hash,
    string Path);

/// <summary>
/// Stores <c>lexicon.json</c> at the project root, atomically, with the hash
/// checked on read.
/// </summary>
public sealed class PronunciationLexiconStore
{
    public const string FileName = "lexicon.json";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;

    public PronunciationLexiconStore(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    public string Path => System.IO.Path.Combine(_projectDirectory, FileName);

    public bool Exists() => File.Exists(Path);

    public async Task<StoredPronunciationLexicon> SaveAsync(
        PronunciationLexicon lexicon,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lexicon);

        var hash = lexicon.Hash();
        Directory.CreateDirectory(_projectDirectory);
        var document = new StoredDocument(SchemaVersion, hash, lexicon.Entries);
        var temporary = $"{Path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(
                temporary,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, Path, overwrite: true);
        return new StoredPronunciationLexicon(lexicon, hash, Path);
    }

    /// <exception cref="InvalidDataException">The lexicon is missing, malformed or changed by hand.</exception>
    public async Task<StoredPronunciationLexicon> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            throw new InvalidDataException(
                $"Project '{_projectDirectory}' has no pronunciation lexicon; run "
                + "'voice lexicon set --project <id> --term <term> --replacement <text>' first.");
        }

        StoredDocument document;
        try
        {
            document = JsonSerializer.Deserialize<StoredDocument>(
                    await File.ReadAllTextAsync(Path, cancellationToken).ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Lexicon '{Path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Lexicon '{Path}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Lexicon '{Path}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        if (document.Entries is null)
        {
            throw new InvalidDataException($"Lexicon '{Path}' has no entries.");
        }

        var lexicon = PronunciationLexicon.Create(document.Entries);
        var hash = lexicon.Hash();
        if (!string.Equals(hash, document.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Lexicon '{Path}' does not match its stored hash; edit it with "
                + "'voice lexicon set' instead of by hand.");
        }

        return new StoredPronunciationLexicon(lexicon, hash, Path);
    }

    private sealed record StoredDocument(
        int SchemaVersion,
        string Hash,
        IReadOnlyList<LexiconEntry>? Entries);
}
