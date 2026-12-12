using System.Text.Json;
using StoryForge.ShortDrama.Shots;

namespace StoryForge.App.Storage.Projects;

/// <summary>A loaded style bible and the hash its content produced.</summary>
public sealed record StoredStyleBible(ProjectStyleBible Bible, string Hash, string Path);

/// <summary>
/// Stores one <c>style-bible.json</c> at the project root. The file is replaced
/// atomically and its stored hash is checked on read, so a hand-edited bible
/// cannot silently change the prompts a shot was generated from.
/// </summary>
public sealed class StyleBibleStore
{
    public const string FileName = "style-bible.json";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;

    public StyleBibleStore(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    public string Path => System.IO.Path.Combine(_projectDirectory, FileName);

    public bool Exists() => File.Exists(Path);

    /// <summary>Writes the bible and returns its stored hash.</summary>
    public async Task<StoredStyleBible> SaveAsync(
        ProjectStyleBible bible,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bible);
        bible.Validate();

        var hash = bible.Hash();
        Directory.CreateDirectory(_projectDirectory);
        var document = new StoredDocument(SchemaVersion, hash, bible);
        var temporary = $"{Path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(
                temporary,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, Path, overwrite: true);

        return new StoredStyleBible(bible, hash, Path);
    }

    /// <summary>Loads the project's bible.</summary>
    /// <exception cref="InvalidDataException">
    /// The bible is missing, malformed, invalid, or does not match its stored hash.
    /// </exception>
    public async Task<StoredStyleBible> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            throw new InvalidDataException(
                $"Project '{_projectDirectory}' has no style bible; run "
                + "'episode shots style --project <id> --style ... --palette ... "
                + "--era ... --aspect ...' first.");
        }

        StoredDocument document;
        try
        {
            document = JsonSerializer.Deserialize<StoredDocument>(
                    await File.ReadAllTextAsync(Path, cancellationToken)
                        .ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Style bible '{Path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Style bible '{Path}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Style bible '{Path}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        if (document.Bible is null)
        {
            throw new InvalidDataException($"Style bible '{Path}' has no content.");
        }

        document.Bible.Validate();
        var hash = document.Bible.Hash();
        if (!string.Equals(hash, document.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Style bible '{Path}' does not match its stored hash; edit it with "
                + "'episode shots style' instead of by hand.");
        }

        return new StoredStyleBible(document.Bible, hash, Path);
    }

    private sealed record StoredDocument(
        int SchemaVersion,
        string Hash,
        ProjectStyleBible? Bible);
}
