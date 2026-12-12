using System.Text;
using System.Text.Json;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Sfx;

namespace StoryForge.App.Storage.Projects;

/// <summary>A stored sound-effect manifest and its revision hash.</summary>
public sealed record StoredSfxManifest(
    IReadOnlyList<SoundEffectAsset> Assets,
    string Hash,
    string Path)
{
    public IReadOnlyDictionary<string, SoundEffectAsset> ById() =>
        Assets.ToDictionary(asset => asset.Id, StringComparer.Ordinal);
}

/// <summary>
/// The curated sound-effect manifest at <c>sfx/manifest.json</c>. Every entry
/// records its source, licence and library path; the revision hash covers all
/// of them, so a plan can be tied to the exact library it used.
/// </summary>
public sealed class SfxManifestStore
{
    public const string DirectoryName = "sfx";
    public const string ManifestFileName = "manifest.json";
    public const string LibraryDirectoryName = "library";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;

    public SfxManifestStore(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    public string ManifestPath => System.IO.Path.Combine(
        _projectDirectory, DirectoryName, ManifestFileName);

    public string LibraryDirectory => System.IO.Path.Combine(
        _projectDirectory, DirectoryName, LibraryDirectoryName);

    /// <summary>Absolute path of an asset inside the project library.</summary>
    public string ResolveLibraryPath(SoundEffectAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        asset.Validate();
        return System.IO.Path.Combine(
            LibraryDirectory, asset.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
    }

    /// <summary>Writes the manifest, replacing it atomically.</summary>
    /// <exception cref="InvalidDataException">
    /// An asset is invalid or two assets share an id.
    /// </exception>
    public async Task<StoredSfxManifest> SaveAsync(
        IEnumerable<SoundEffectAsset> assets,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var ordered = assets.OrderBy(asset => asset.Id, StringComparer.Ordinal).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in ordered)
        {
            asset.Validate();
            if (!seen.Add(asset.Id))
            {
                throw new InvalidDataException(
                    $"The sound-effect manifest repeats id '{asset.Id}'.");
            }
        }

        var hash = Hash(ordered);
        var document = new ManifestDocument(SchemaVersion, hash, ordered);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ManifestPath)!);
        await WriteAtomicallyAsync(
                ManifestPath,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        return new StoredSfxManifest(ordered, hash, ManifestPath);
    }

    /// <summary>Loads and verifies the manifest.</summary>
    /// <exception cref="InvalidDataException">The manifest is missing, malformed or edited.</exception>
    public async Task<StoredSfxManifest> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ManifestPath))
        {
            throw new InvalidDataException(
                $"Project has no sound-effect manifest at '{ManifestPath}'; "
                + "add an effect with 'sfx add' first.");
        }

        ManifestDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ManifestDocument>(
                    await File.ReadAllTextAsync(ManifestPath, cancellationToken)
                        .ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Manifest '{ManifestPath}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Manifest '{ManifestPath}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Manifest '{ManifestPath}' has schema version {document.SchemaVersion}; "
                + $"expected {SchemaVersion}.");
        }

        var assets = document.Assets
            ?? throw new InvalidDataException($"Manifest '{ManifestPath}' has no assets.");
        foreach (var asset in assets)
        {
            asset.Validate();
        }

        var hash = Hash(assets);
        if (!string.Equals(hash, document.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Manifest '{ManifestPath}' does not match its stored hash; edit it with "
                + "'sfx add' instead of by hand.");
        }

        return new StoredSfxManifest(
            assets.OrderBy(asset => asset.Id, StringComparer.Ordinal).ToArray(),
            hash,
            ManifestPath);
    }

    /// <summary>The revision hash of a set of assets.</summary>
    public static string Hash(IEnumerable<SoundEffectAsset> assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var text = new StringBuilder();
        foreach (var asset in assets.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            asset.Validate();
            text.Append('\n').Append(asset.CanonicalText());
        }

        return ArtifactContentHash.OfText(text.ToString());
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

    private sealed record ManifestDocument(
        int SchemaVersion,
        string Hash,
        IReadOnlyList<SoundEffectAsset>? Assets);
}

/// <summary>One placement's durable outcome.</summary>
public sealed record SfxResultRecord
{
    public required string PlacementId { get; init; }

    public required string EffectId { get; init; }

    public required string SceneId { get; init; }

    public required string Status { get; init; }

    public required string PlanHash { get; init; }

    public string? Source { get; init; }

    public string? Licence { get; init; }

    public string? Attribution { get; init; }

    public string? Engine { get; init; }

    public double? DurationSeconds { get; init; }

    public string? MediaId { get; init; }

    public string? Path { get; init; }

    public string? ContentHash { get; init; }

    public string? Error { get; init; }
}

/// <summary>Stored placements and results for one outline record.</summary>
public sealed record StoredSfxPlan(SfxPlan Plan, string Hash, string Path);

public sealed record StoredSfxResults(
    IReadOnlyList<SfxResultRecord> Results,
    string Path,
    string? PlanHash,
    bool Stale);

/// <summary>
/// Stores one episode's placement plan and results under
/// <c>sfx/&lt;record-id&gt;/</c>. Results from another plan version are reported
/// stale instead of being presented as current.
/// </summary>
public sealed class SfxPlacementStore
{
    public const string PlanFileName = "placements.json";
    public const string PlanMarkdownFileName = "placements.md";
    public const string ResultsFileName = "results.json";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _projectDirectory;
    private readonly string _scopeId;

    public SfxPlacementStore(string projectDirectory, string scopeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        if (scopeId.IndexOfAny(new[] { '/', '\\' }) >= 0 || scopeId is "." or "..")
        {
            throw new ArgumentException(
                "A sound-effect scope must be a single directory name.", nameof(scopeId));
        }

        _projectDirectory = projectDirectory;
        _scopeId = scopeId;
    }

    public string DirectoryPath => System.IO.Path.Combine(
        _projectDirectory, SfxManifestStore.DirectoryName, _scopeId);

    public string PlanPath => System.IO.Path.Combine(DirectoryPath, PlanFileName);

    public string ResultsPath => System.IO.Path.Combine(DirectoryPath, ResultsFileName);

    public async Task<StoredSfxPlan> SavePlanAsync(
        SfxPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Directory.CreateDirectory(DirectoryPath);
        var hash = plan.Hash();
        var document = new PlanDocument(
            SchemaVersion,
            hash,
            plan.ScenePlanHash,
            plan.ManifestHash,
            plan.Placements,
            plan.ScenesWithoutEffects);
        await WriteAtomicallyAsync(
                PlanPath,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteAtomicallyAsync(
                System.IO.Path.Combine(DirectoryPath, PlanMarkdownFileName),
                plan.RenderMarkdown(),
                cancellationToken)
            .ConfigureAwait(false);
        return new StoredSfxPlan(plan, hash, PlanPath);
    }

    public async Task<StoredSfxPlan> LoadPlanAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(PlanPath))
        {
            throw new InvalidDataException(
                $"Outline '{_scopeId}' has no sound-effect plan; run 'sfx plan' first.");
        }

        PlanDocument document;
        try
        {
            document = JsonSerializer.Deserialize<PlanDocument>(
                    await File.ReadAllTextAsync(PlanPath, cancellationToken).ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Sound-effect plan '{PlanPath}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Sound-effect plan '{PlanPath}' is not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Sound-effect plan '{PlanPath}' has schema version "
                + $"{document.SchemaVersion}; expected {SchemaVersion}.");
        }

        var plan = new SfxPlan
        {
            ScenePlanHash = document.ScenePlanHash,
            ManifestHash = document.ManifestHash,
            Placements = document.Placements ?? throw new InvalidDataException(
                $"Sound-effect plan '{PlanPath}' has no placements."),
            ScenesWithoutEffects = document.ScenesWithoutEffects ?? Array.Empty<string>(),
        };
        var hash = plan.Hash();
        if (!string.Equals(hash, document.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Sound-effect plan '{PlanPath}' does not match its stored hash; "
                + "run 'sfx plan' again.");
        }

        return new StoredSfxPlan(plan, hash, PlanPath);
    }

    public async Task<StoredSfxResults> LoadResultsAsync(
        string? currentPlanHash = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ResultsPath))
        {
            return new StoredSfxResults(
                Array.Empty<SfxResultRecord>(), ResultsPath, null, Stale: false);
        }

        ResultsDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ResultsDocument>(
                    await File.ReadAllTextAsync(ResultsPath, cancellationToken)
                        .ConfigureAwait(false),
                    JsonOptions)
                ?? throw new InvalidDataException($"Sound-effect results '{ResultsPath}' are empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Sound-effect results '{ResultsPath}' are not valid JSON.", exception);
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException(
                $"Sound-effect results '{ResultsPath}' have schema version "
                + $"{document.SchemaVersion}; expected {SchemaVersion}.");
        }

        var stale = currentPlanHash is not null
            && !string.Equals(document.PlanHash, currentPlanHash, StringComparison.Ordinal);
        return new StoredSfxResults(
            document.Results ?? Array.Empty<SfxResultRecord>(),
            ResultsPath,
            document.PlanHash,
            stale);
    }

    public async Task<StoredSfxResults> SaveResultsAsync(
        string planHash,
        IEnumerable<SfxResultRecord> results,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planHash);
        ArgumentNullException.ThrowIfNull(results);
        Directory.CreateDirectory(DirectoryPath);
        var ordered = results
            .Select(result => result with { PlanHash = planHash })
            .OrderBy(result => result.PlacementId, StringComparer.Ordinal)
            .ToArray();
        var document = new ResultsDocument(SchemaVersion, planHash, ordered);
        await WriteAtomicallyAsync(
                ResultsPath,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        return new StoredSfxResults(ordered, ResultsPath, planHash, Stale: false);
    }

    /// <summary>Writes a file through a temporary sibling, so a crash leaves no partial file.</summary>
    public static async Task WriteAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            await File.WriteAllTextAsync(temporary, content, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }

    private sealed record PlanDocument(
        int SchemaVersion,
        string Hash,
        string ScenePlanHash,
        string ManifestHash,
        IReadOnlyList<SfxPlacement>? Placements,
        IReadOnlyList<string>? ScenesWithoutEffects);

    private sealed record ResultsDocument(
        int SchemaVersion,
        string PlanHash,
        IReadOnlyList<SfxResultRecord>? Results);
}

/// <summary>Writes the credits the used effects require.</summary>
public static class SfxCredits
{
    /// <summary>
    /// Renders credits from stored placement results. An effect generated by the
    /// media service is credited even though the manifest does not list it,
    /// because the result carries its own licence and attribution.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// A placed effect needs attribution but its result carries none.
    /// </exception>
    public static string Render(IEnumerable<SfxResultRecord> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var entries = new List<CreditEntry>();
        foreach (var result in results)
        {
            var licence = result.Licence ?? string.Empty;
            if (result.Status != "placed")
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(licence))
            {
                throw new InvalidDataException(
                    $"Sound effect '{result.EffectId}' has no recorded licence, so it "
                    + "cannot be credited; render it again.");
            }

            if (!LicencePolicy.RequiresAttribution(licence))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(result.Attribution))
            {
                throw new InvalidDataException(
                    $"Sound effect '{result.EffectId}' uses licence '{licence}', which "
                    + "requires attribution; record the exact credit line.");
            }

            var source = string.IsNullOrWhiteSpace(result.Source)
                ? string.IsNullOrWhiteSpace(result.Engine)
                    ? "generated"
                    : $"generated with {result.Engine}"
                : result.Source;
            entries.Add(new CreditEntry(result.EffectId, result.Attribution, licence, source));
        }

        return Render(entries);
    }

    private sealed record CreditEntry(
        string Id,
        string Attribution,
        string Licence,
        string Source);

    private static string Render(IEnumerable<CreditEntry> entries)
    {
        var assets = entries
            .GroupBy(entry => entry.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
        var text = new StringBuilder()
            .Append("# Sound effect credits\n\n")
            .Append("Every sound effect below is used under the terms shown.\n");
        foreach (var asset in assets)
        {
            text.Append("\n- ").Append(asset.Id).Append(" — ")
                .Append(asset.Attribution).Append(" — ")
                .Append(asset.Licence).Append(" — source: ")
                .Append(asset.Source).Append('\n');
        }

        if (assets.Length == 0)
        {
            text.Append("\nNo attribution is required for the effects used.\n");
        }

        return text.ToString().TrimEnd() + "\n";
    }
}
