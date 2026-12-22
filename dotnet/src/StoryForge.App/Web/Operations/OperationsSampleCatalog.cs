using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record DefinitionSampleManifest(
    string SampleKey,
    string Version,
    string? Title,
    IReadOnlyList<DefinitionSampleManifestEntry>? OperationTypes,
    IReadOnlyList<DefinitionSampleManifestEntry>? RecordTypes);

internal sealed record DefinitionSampleManifestEntry(string TypeKey, string File);

/// <summary>
/// Loads versioned sample definitions from the repository sample folder. No
/// industry names appear in runtime code: manifests describe every sample.
/// </summary>
internal sealed class OperationsSampleCatalog
{
    private const string RelativeRoot = "samples/business-operations";
    private readonly string _baseDirectory;

    public OperationsSampleCatalog(string? baseDirectory = null)
    {
        _baseDirectory = baseDirectory ?? ResolveBaseDirectory();
    }

    public IReadOnlyList<DefinitionSampleDto> List()
    {
        if (!Directory.Exists(_baseDirectory))
        {
            return [];
        }

        var samples = new List<DefinitionSampleDto>();
        foreach (var manifestPath in Directory.EnumerateFiles(
                     _baseDirectory,
                     "manifest.json",
                     SearchOption.AllDirectories)
                 .OrderBy(path => path, StringComparer.Ordinal))
        {
            var sample = Load(manifestPath);
            if (sample is not null)
            {
                samples.Add(sample);
            }
        }

        return samples;
    }

    public DefinitionSampleDto? Find(string? sampleKey, string? version)
    {
        var samples = List();
        if (string.IsNullOrWhiteSpace(sampleKey))
        {
            return samples.Count == 1 ? samples[0] : null;
        }

        return samples.FirstOrDefault(sample =>
            string.Equals(sample.SampleKey, sampleKey.Trim(), StringComparison.Ordinal)
            && (string.IsNullOrWhiteSpace(version)
                || string.Equals(sample.Version, version.Trim(), StringComparison.Ordinal)));
    }

    private static DefinitionSampleDto? Load(string manifestPath)
    {
        var directory = Path.GetDirectoryName(manifestPath);
        if (directory is null)
        {
            return null;
        }

        DefinitionSampleManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<DefinitionSampleManifest>(
                File.ReadAllText(manifestPath),
                OperationsJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (manifest is null
            || !OperationsDefinitionValidator.IsSafeToken(manifest.SampleKey, 64)
            || !OperationsDefinitionValidator.IsSafeToken(manifest.Version, 64))
        {
            return null;
        }

        var operationTypes = new List<OperationTypeDefinitionDraft>();
        foreach (var entry in manifest.OperationTypes ?? [])
        {
            if (!TryResolveFile(directory, entry.File, out var path))
            {
                return null;
            }

            var draft = JsonSerializer.Deserialize<OperationTypeDefinitionDraft>(
                File.ReadAllText(path),
                OperationsJson.Options);
            if (draft is null)
            {
                return null;
            }

            draft = OperationsDefinitionValidator.NormalizeOperationType(draft);
            if (!string.Equals(draft.TypeKey, entry.TypeKey, StringComparison.Ordinal))
            {
                return null;
            }

            operationTypes.Add(draft);
        }

        var recordTypes = new List<RecordTypeDefinitionDraft>();
        foreach (var entry in manifest.RecordTypes ?? [])
        {
            if (!TryResolveFile(directory, entry.File, out var path))
            {
                return null;
            }

            var draft = JsonSerializer.Deserialize<RecordTypeDefinitionDraft>(
                File.ReadAllText(path),
                OperationsJson.Options);
            if (draft is null)
            {
                return null;
            }

            draft = OperationsDefinitionValidator.NormalizeRecordType(draft);
            if (!string.Equals(draft.TypeKey, entry.TypeKey, StringComparison.Ordinal))
            {
                return null;
            }

            recordTypes.Add(draft);
        }

        return new DefinitionSampleDto(
            manifest.SampleKey,
            manifest.Version,
            manifest.Title,
            operationTypes,
            recordTypes);
    }

    private static bool TryResolveFile(string directory, string? relativePath, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath))
        {
            return false;
        }

        var root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(directory, relativePath));
        if (!candidate.StartsWith(root, StringComparison.Ordinal)
            || !File.Exists(candidate))
        {
            return false;
        }

        path = candidate;
        return true;
    }

    private static string ResolveBaseDirectory()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, RelativeRoot),
            Path.Combine(Directory.GetCurrentDirectory(), RelativeRoot),
        };
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            candidates.Add(Path.Combine(directory.FullName, RelativeRoot));
            directory = directory.Parent;
        }

        return candidates.FirstOrDefault(Directory.Exists)
            ?? candidates[0];
    }
}
