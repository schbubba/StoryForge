using System.Text;
using System.Text.Json;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage;

/// <summary>
/// One artifact version's exact stored text plus an optional structured form
/// when the version has a JSON sidecar (a brief, outline or scene plan).
/// </summary>
public sealed record ProjectArtifactContent(
    ArtifactNode Node,
    string Text,
    StoredRevision? Revision,
    JsonElement? Structured = null,
    ProjectMediaContent? Media = null);

/// <summary>
/// A resolved media node: where the file is and what it is. The bytes stay on
/// disk; callers that need them open the path.
/// </summary>
public sealed record ProjectMediaContent(
    string MediaId,
    string Path,
    string MediaType,
    string ContentHash,
    long ByteLength,
    double? DurationSeconds,
    int? Width,
    int? Height);

/// <summary>
/// Reads one graph node. Revision results live in the revision store; episode
/// outline and scene-plan nodes read their structured sidecar; a brief node reads
/// the brief from its record; every other node names a draft record, and the file
/// is selected by the node's content hash so the exact version is returned even
/// when a record holds several artifacts.
/// </summary>
public sealed class ProjectArtifactContentReader
{
    private static readonly JsonSerializerOptions StructuredOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly RevisionStore _revisions;
    private readonly QaReportStore _qa;
    private readonly TimeProvider _clock;

    public ProjectArtifactContentReader(RevisionStore revisions, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        ArgumentNullException.ThrowIfNull(clock);
        _revisions = revisions;
        _clock = clock;
        _qa = new QaReportStore(clock);
    }

    public async Task<ProjectArtifactContent> ReadAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(node);

        if (node.ContentHash is not string contentHash)
        {
            throw new InvalidDataException(
                $"Artifact '{node.Ref}' has no content hash and cannot be read.");
        }

        if (node.RecordId is not string recordId)
        {
            throw new InvalidDataException(
                $"Artifact '{node.Ref}' has no record or revision id.");
        }

        var revision = await _revisions
            .TryReadAsync(projectDirectory, recordId, cancellationToken)
            .ConfigureAwait(false);
        if (revision is not null)
        {
            if (revision.Request.Result != node.Ref)
            {
                throw new InvalidDataException(
                    $"Revision '{recordId}' holds '{revision.Request.Result}', not '{node.Ref}'.");
            }

            if (!string.Equals(revision.Request.ContentHash, contentHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Revision '{recordId}' does not match the graph content hash.");
            }

            return new ProjectArtifactContent(node, revision.Text, revision);
        }

        if (string.Equals(node.ArtifactType, ArtifactTypes.Brief, StringComparison.Ordinal))
        {
            return await ReadBriefAsync(
                    projectDirectory, node, recordId, contentHash, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.Equals(node.ArtifactType, ArtifactTypes.Media, StringComparison.Ordinal))
        {
            foreach (var path in MediaStore.CandidatePaths(projectDirectory, recordId))
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken)
                    .ConfigureAwait(false);
                if (!string.Equals(
                        MediaStore.Sha256(bytes), contentHash, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Media '{recordId}' does not match artifact '{node.Ref}'.");
                }

                var text = string.Equals(
                    Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase)
                    ? Encoding.UTF8.GetString(bytes)
                    : Convert.ToBase64String(bytes);
                return new ProjectArtifactContent(node, text, Revision: null);
            }

            throw new InvalidDataException(
                $"Media '{recordId}' is missing for artifact '{node.Ref}'.");
        }

        if (ArtifactTypes.IsMedia(node.ArtifactType))
        {
            return await ReadMediaAssetAsync(
                    projectDirectory, node, recordId, contentHash, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.Equals(node.ArtifactType, ArtifactTypes.ToolResult, StringComparison.Ordinal))
        {
            var path = Path.Combine(
                projectDirectory, ToolResultStore.DirectoryName, $"{recordId}.json");
            if (!File.Exists(path))
            {
                throw new InvalidDataException(
                    $"Tool result '{recordId}' is missing for artifact '{node.Ref}'.");
            }

            ArtifactTextLimit.EnsureFileSize(path);
            var text = await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(
                    ArtifactContentHash.OfText(text), contentHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Tool result '{recordId}' does not match artifact '{node.Ref}'.");
            }

            return new ProjectArtifactContent(node, text, Revision: null);
        }

        var episode = await TryReadEpisodeArtifactAsync(
                projectDirectory, node, recordId, contentHash, cancellationToken)
            .ConfigureAwait(false);
        if (episode is not null)
        {
            return episode;
        }

        var drafts = CreateDraftStore(projectDirectory);
        var manifest = await drafts
            .ReadManifestAsync(recordId, cancellationToken)
            .ConfigureAwait(false);
        foreach (var file in manifest)
        {
            var text = await drafts
                .ReadArtifactFileAsync(recordId, file, cancellationToken)
                .ConfigureAwait(false);
            if (string.Equals(
                ArtifactContentHash.OfText(text), contentHash, StringComparison.Ordinal))
            {
                return new ProjectArtifactContent(node, text, Revision: null);
            }
        }

        throw new InvalidDataException(
            $"No file in record '{recordId}' matches artifact '{node.Ref}' content hash.");
    }

    /// <summary>Latest QA report recorded for this exact version, if any.</summary>
    public async Task<StoredQaReport?> ReadQaAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(node);

        if (node.RecordId is not string recordId || node.ContentHash is not string contentHash)
        {
            return null;
        }

        var directory = Path.Combine(projectDirectory, "drafts", recordId);
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var reports = await _qa
            .ReadAllAsync(directory, artifactId: null, cancellationToken)
            .ConfigureAwait(false);
        return reports.LastOrDefault(stored => string.Equals(
            stored.Report.Artifact.ContentHash, contentHash, StringComparison.Ordinal));
    }

    private async Task<ProjectArtifactContent> ReadMediaAssetAsync(
        string projectDirectory,
        ArtifactNode node,
        string recordId,
        string contentHash,
        CancellationToken cancellationToken)
    {
        var manifest = await new MediaArtifactStore(_clock)
            .ReadManifestAsync(projectDirectory, recordId, cancellationToken)
            .ConfigureAwait(false);
        if (manifest is null)
        {
            throw new InvalidDataException(
                $"Media asset '{recordId}' is missing for artifact '{node.Ref}'.");
        }

        if (!string.Equals(
                manifest.Asset.ArtifactType, node.ArtifactType, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Media asset '{recordId}' is a '{manifest.Asset.ArtifactType}', "
                + $"not a '{node.ArtifactType}'.");
        }

        if (!string.Equals(
                manifest.Asset.ContentHash, contentHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Media asset '{recordId}' does not match artifact '{node.Ref}'.");
        }

        var path = MediaArtifactStore.PathFor(
            projectDirectory, manifest.Asset.MediaId, manifest.Asset.FileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException(
                $"Media file for '{recordId}' is missing at '{path}'.");
        }

        var length = new FileInfo(path).Length;
        if (length != manifest.Asset.ByteLength)
        {
            throw new InvalidDataException(
                $"Media file for '{recordId}' is {length} bytes, "
                + $"not the recorded {manifest.Asset.ByteLength}.");
        }

        return new ProjectArtifactContent(
            node,
            string.Empty,
            Revision: null,
            Media: new ProjectMediaContent(
                manifest.Asset.MediaId,
                path,
                manifest.Asset.MediaType,
                manifest.Asset.ContentHash,
                manifest.Asset.ByteLength,
                manifest.Asset.DurationSeconds,
                manifest.Asset.Width,
                manifest.Asset.Height));
    }

    private async Task<ProjectArtifactContent> ReadBriefAsync(
        string projectDirectory,
        ArtifactNode node,
        string recordId,
        string contentHash,
        CancellationToken cancellationToken)
    {
        var brief = await CreateDraftStore(projectDirectory)
            .ReadBriefAsync(recordId, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            BriefCanonicalizer.ComputeHash(brief), contentHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Brief record '{recordId}' does not match artifact '{node.Ref}'.");
        }

        var structured = JsonSerializer.SerializeToElement(brief, StructuredOptions);
        return new ProjectArtifactContent(
            node, structured.GetRawText(), Revision: null, structured.Clone());
    }

    private async Task<ProjectArtifactContent?> TryReadEpisodeArtifactAsync(
        string projectDirectory,
        ArtifactNode node,
        string recordId,
        string contentHash,
        CancellationToken cancellationToken)
    {
        if (node.ArtifactType is not (ArtifactTypes.Outline or ArtifactTypes.ScenePlan))
        {
            return null;
        }

        var directory = Path.Combine(projectDirectory, "drafts", recordId);
        if (!File.Exists(Path.Combine(directory, "outline.json")))
        {
            return null;
        }

        if (node.ArtifactType == ArtifactTypes.Outline)
        {
            var markdown = await ReadMatchingFileAsync(
                    directory, "outline.md", contentHash, cancellationToken)
                .ConfigureAwait(false);
            if (markdown is null)
            {
                return null;
            }

            var structured = await ReadSidecarAsync(
                    Path.Combine(directory, "outline.json"),
                    "outline",
                    contentHash,
                    cancellationToken)
                .ConfigureAwait(false);
            return new ProjectArtifactContent(
                node, markdown, Revision: null, structured?.Clone());
        }

        var planMarkdown = await ReadMatchingFileAsync(
                directory, "scene-plan.md", contentHash, cancellationToken)
            .ConfigureAwait(false);
        if (planMarkdown is null)
        {
            return null;
        }

        var plan = await ReadScenePlanAsync(directory, contentHash, cancellationToken)
            .ConfigureAwait(false);
        return new ProjectArtifactContent(
            node, planMarkdown, Revision: null, plan?.Clone());
    }

    private static async Task<string?> ReadMatchingFileAsync(
        string directory,
        string fileName,
        string contentHash,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path))
        {
            return null;
        }

        ArtifactTextLimit.EnsureFileSize(path);
        var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return string.Equals(
            ArtifactContentHash.OfText(text), contentHash, StringComparison.Ordinal)
            ? text
            : null;
    }

    private static async Task<JsonElement?> ReadSidecarAsync(
        string path,
        string property,
        string contentHash,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        ArtifactTextLimit.EnsureFileSize(path);
        try
        {
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("outlineHash", out var hash)
                || !string.Equals(
                    hash.GetString(), contentHash, StringComparison.Ordinal)
                || !document.RootElement.TryGetProperty(property, out var structured))
            {
                return null;
            }

            return structured.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<JsonElement?> ReadScenePlanAsync(
        string directory,
        string contentHash,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, "scene-plan.json");
        if (!File.Exists(path))
        {
            return null;
        }

        ArtifactTextLimit.EnsureFileSize(path);
        try
        {
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("plan", out var planElement))
            {
                return null;
            }

            var plan = planElement.Deserialize<EpisodeScenePlan>(StructuredOptions);
            if (plan is null
                || !string.Equals(
                    ArtifactContentHash.OfText(plan.RenderMarkdown()),
                    contentHash,
                    StringComparison.Ordinal))
            {
                return null;
            }

            return planElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private DraftStore CreateDraftStore(string projectDirectory) =>
        new(
            new DraftStoreOptions { Directory = Path.Combine(projectDirectory, "drafts") },
            _clock);
}
