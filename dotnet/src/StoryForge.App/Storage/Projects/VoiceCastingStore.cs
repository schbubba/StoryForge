using System.Text.Json;
using StoryForge.ShortDrama.Voice;

namespace StoryForge.App.Storage.Projects;

/// <summary>A loaded casting map and the files that hold it.</summary>
public sealed record StoredVoiceCasting(VoiceCastingMap Casting, string Hash, string Path);

/// <summary>
/// Stores <c>voices.json</c> at the project root. The file is replaced
/// atomically and its hash is checked on read, so an edited cast cannot
/// silently change what a rendered line was produced from.
/// </summary>
public sealed class VoiceCastingStore
{
    public const string FileName = "voices.json";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;

    public VoiceCastingStore(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    public string Path => System.IO.Path.Combine(_projectDirectory, FileName);

    public bool Exists() => File.Exists(Path);

    public async Task<StoredVoiceCasting> SaveAsync(
        VoiceCastingMap casting,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(casting);

        var hash = casting.Hash();
        Directory.CreateDirectory(_projectDirectory);
        var document = new StoredDocument(SchemaVersion, hash, casting.Voices);
        var temporary = $"{Path}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(
                temporary,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporary, Path, overwrite: true);
        return new StoredVoiceCasting(casting, hash, Path);
    }

    /// <exception cref="InvalidDataException">The cast is missing, malformed or changed by hand.</exception>
    public async Task<StoredVoiceCasting> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            throw new InvalidDataException(
                $"Project '{_projectDirectory}' has no voice cast; run "
                + "'voice cast set --project <id> --character <id> --engine <engine> "
                + "--voice <voice>' first.");
        }

        StoredDocument document;
        try
        {
            document = JsonSerializer.Deserialize<StoredDocument>(
                    await File.ReadAllTextAsync(Path, cancellationToken).ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Voice cast '{Path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Voice cast '{Path}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Voice cast '{Path}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        if (document.Voices is null)
        {
            throw new InvalidDataException($"Voice cast '{Path}' has no voices.");
        }

        var casting = VoiceCastingMap.Create(document.Voices);
        var hash = casting.Hash();
        if (!string.Equals(hash, document.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Voice cast '{Path}' does not match its stored hash; edit it with "
                + "'voice cast set' instead of by hand.");
        }

        return new StoredVoiceCasting(casting, hash, Path);
    }

    private sealed record StoredDocument(
        int SchemaVersion,
        string Hash,
        IReadOnlyList<VoiceCastEntry>? Voices);
}
