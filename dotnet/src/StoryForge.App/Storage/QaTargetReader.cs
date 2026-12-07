using StoryForge.Core.Artifacts;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;
using StoryForge.Core.Qa;

namespace StoryForge.App.Storage;

/// <summary>The exact artifact text and metadata a QA run evaluates.</summary>
public sealed record QaTarget(
    string Directory,
    string RecordId,
    string ArtifactId,
    string ArtifactType,
    string? Version,
    string Text,
    string ContentHash,
    EpisodeBrief Brief,
    QaDeterministicReport Deterministic,
    string? EpisodeId = null,
    int? SceneNumber = null,
    string? SceneId = null,
    IReadOnlyList<string>? SceneCharacterIds = null,
    string? LocationId = null,
    IReadOnlyList<string>? SceneProps = null);

/// <summary>
/// Resolves a saved episode or legacy draft into the text QA can evaluate.
/// Episode artifacts use their content hash as the immutable version; legacy
/// records keep the graph identity they already have.
/// </summary>
public sealed class QaTargetReader
{
    private readonly QaDeterministicChecker _checker;

    public QaTargetReader(QaDeterministicChecker checker)
    {
        ArgumentNullException.ThrowIfNull(checker);
        _checker = checker;
    }

    public async Task<QaTarget> LoadAsync(
        DraftStore store,
        string id,
        string? sceneId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var directory = ResolveDirectory(store.Directory, id);
        if (File.Exists(Path.Combine(directory, "outline.json")))
        {
            return await LoadEpisodeAsync(
                    store, directory, sceneId, cancellationToken)
                .ConfigureAwait(false);
        }

        if (File.Exists(Path.Combine(directory, "record.json")))
        {
            var recordId = Path.GetFileName(directory);
            if (!string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(directory)!),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(store.Directory)),
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "Legacy draft QA requires a record under the drafts directory; "
                    + "pass its id instead of a path.");
            }

            return await LoadLegacyAsync(store, recordId, directory, sceneId, cancellationToken)
                .ConfigureAwait(false);
        }

        throw new InvalidDataException(
            $"No episode outline or draft record '{id}' exists under '{store.Directory}'.");
    }

    private async Task<QaTarget> LoadEpisodeAsync(
        DraftStore store,
        string directory,
        string? sceneId,
        CancellationToken cancellationToken)
    {
        var outline = await store.LoadOutlineAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var recordId = Path.GetFileName(outline.Directory);

        if (sceneId is not null)
        {
            var plan = await store.LoadScenePlanAsync(directory, cancellationToken)
                .ConfigureAwait(false);
            var planned = plan.Plan.Scenes.FirstOrDefault(scene =>
                string.Equals(scene.Id, sceneId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Scene '{sceneId}' is not part of the stored scene plan.");
            var scene = (await store.LoadScenesAsync(directory, cancellationToken)
                    .ConfigureAwait(false))
                .FirstOrDefault(candidate =>
                    string.Equals(candidate.SceneId, sceneId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Scene '{sceneId}' has not been generated; run 'episode generate' first.");

            var deterministic = _checker.Check(
                outline.Brief,
                scene.Text,
                sceneId,
                planned.TargetWords);
            return new QaTarget(
                outline.Directory,
                recordId,
                $"{recordId}:{sceneId}",
                ArtifactTypes.Scene,
                Version: null,
                scene.Text,
                ArtifactContentHash.OfText(scene.Text),
                outline.Brief,
                deterministic,
                EpisodeId: outline.Scope.EpisodeId,
                SceneNumber: planned.Number,
                SceneId: planned.Id,
                SceneCharacterIds: planned.CharacterIds,
                LocationId: planned.LocationId,
                SceneProps: planned.Props);
        }

        var assembly = await store.LoadAssemblyAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var extra = assembly.Assembly.Findings.Select(finding => new QaFinding(
            finding.Code,
            finding.Severity switch
            {
                LintSeverity.Error => QaSeverity.Error,
                LintSeverity.Warning => QaSeverity.Warning,
                _ => QaSeverity.Info,
            },
            finding.Message,
            finding.SceneId));
        var result = _checker.Check(
            outline.Brief,
            assembly.Assembly.Text,
            extraFindings: extra);

        return new QaTarget(
            outline.Directory,
            recordId,
            recordId,
            ArtifactTypes.EpisodeDraft,
            Version: null,
            assembly.Assembly.Text,
            assembly.Assembly.ContentHash,
            outline.Brief,
            result,
            EpisodeId: outline.Scope.EpisodeId);
    }

    private async Task<QaTarget> LoadLegacyAsync(
        DraftStore store,
        string id,
        string directory,
        string? sceneId,
        CancellationToken cancellationToken)
    {
        if (sceneId is not null)
        {
            throw new InvalidDataException(
                "Scene QA requires an outline-first episode directory; legacy records "
                + "have only a complete draft.");
        }

        var summary = await store.ReadSummaryAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(summary.Id, id, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Draft record '{directory}' stores id '{summary.Id}'.");
        }

        var manifest = await store.ReadManifestAsync(id, cancellationToken)
            .ConfigureAwait(false);
        var file = manifest.FirstOrDefault(candidate =>
                string.Equals(
                    candidate.ArtifactType,
                    summary.ArtifactType ?? DraftRecord.EpisodeDraftArtifactType,
                    StringComparison.Ordinal))
            ?? manifest.FirstOrDefault()
            ?? throw new InvalidDataException(
                $"Draft record '{id}' has no content file.");
        var brief = await store.ReadBriefAsync(id, cancellationToken)
            .ConfigureAwait(false);
        var text = await store.ReadArtifactFileAsync(id, file, cancellationToken)
            .ConfigureAwait(false);

        return new QaTarget(
            directory,
            summary.Id,
            summary.ArtifactId ?? summary.Id,
            summary.ArtifactType ?? DraftRecord.EpisodeDraftArtifactType,
            summary.ArtifactVersion?.ToString(),
            text,
            ArtifactContentHash.OfText(text),
            brief,
            _checker.Check(brief, text),
            EpisodeId: summary.EpisodeId);
    }

    private static string ResolveDirectory(string root, string id)
    {
        var candidate = Path.IsPathRooted(id)
            ? Path.GetFullPath(id)
            : Path.GetFullPath(Path.Combine(root, id));

        if (File.Exists(Path.Combine(candidate, "outline.json"))
            || File.Exists(Path.Combine(candidate, "record.json")))
        {
            return candidate;
        }

        if (System.IO.Directory.Exists(root))
        {
            foreach (var directory in System.IO.Directory.EnumerateDirectories(root))
            {
                if (string.Equals(
                    Path.GetFileName(directory), id, StringComparison.OrdinalIgnoreCase)
                    && (File.Exists(Path.Combine(directory, "outline.json"))
                        || File.Exists(Path.Combine(directory, "record.json"))))
                {
                    return directory;
                }
            }
        }

        throw new InvalidDataException($"Artifact '{id}' was not found under '{root}'.");
    }
}
