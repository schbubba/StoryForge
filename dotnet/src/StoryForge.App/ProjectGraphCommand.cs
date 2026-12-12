using System.Globalization;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Repairs project draft records against the artifact graph. It backfills records
/// without identity, and re-attaches identities when the graph committed before
/// the record was updated.
/// </summary>
public sealed class ProjectGraphCommand
{
    private readonly SqliteProjectStore _store;
    private readonly TimeProvider _clock;

    public ProjectGraphCommand(SqliteProjectStore store, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        _store = store;
        _clock = clock;
    }

    /// <summary>
    /// Scans project draft records and repairs missing graph nodes or identities.
    /// A dry run reports the same work without opening the project for writing.
    /// </summary>
    public async Task<int> BackfillAsync(
        string projectId,
        bool dryRun,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var stored = dryRun
            ? await _store.OpenReadOnlyAsync(projectId, cancellationToken).ConfigureAwait(false)
            : await _store.OpenAsync(projectId, cancellationToken).ConfigureAwait(false);
        var draftsDirectory = Path.Combine(stored.Directory, "drafts");
        var repository = new ArtifactGraphRepository(new ProjectDatabase(stored.Directory));
        var snapshot = await repository.LoadSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var graph = snapshot.Graph;
        var recorder = new DraftArtifactRecorder(repository);
        var draftStore = new DraftStore(
            new DraftStoreOptions { Directory = draftsDirectory },
            _clock);

        var scan = await ReadSummariesAsync(draftStore, cancellationToken)
            .ConfigureAwait(false);
        var pendingLinks = new List<(
            DraftRecordSummary Summary, ArtifactRef Ref, string ArtifactType)>();
        var scanned = 0;
        var alreadyLinked = 0;
        var reconciled = 0;
        var backfilled = 0;
        var skipped = 0;
        var unlinked = 0;

        await output.WriteLineAsync($"project: {stored.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"dry-run: {dryRun.ToString().ToLowerInvariant()}")
            .ConfigureAwait(false);

        foreach (var (recordId, reason) in scan.Failures)
        {
            scanned++;
            skipped++;
            await WriteSkipAsync(output, recordId, reason).ConfigureAwait(false);
        }

        foreach (var summary in scan.Summaries)
        {
            scanned++;
            if (!string.Equals(summary.ProjectId, stored.Project.Id, StringComparison.Ordinal))
            {
                skipped++;
                await WriteSkipAsync(output, summary.Id, "record is not in this project")
                    .ConfigureAwait(false);
                continue;
            }

            if (summary.ArtifactType is null)
            {
                skipped++;
                await WriteSkipAsync(output, summary.Id, "record has no artifact type")
                    .ConfigureAwait(false);
                continue;
            }

            var artifactType = summary.ArtifactType;
            if (summary.ArtifactId is not null || summary.ArtifactVersion is not null)
            {
                if (summary.ArtifactId is null || summary.ArtifactVersion is null)
                {
                    skipped++;
                    await WriteSkipAsync(output, summary.Id, "partial artifact identity")
                        .ConfigureAwait(false);
                    continue;
                }

                var identity = new ArtifactRef(summary.ArtifactId, summary.ArtifactVersion.Value);
                if (graph.TryGetNode(identity, out var node)
                    && string.Equals(node!.RecordId, summary.Id, StringComparison.Ordinal))
                {
                    alreadyLinked++;
                }
                else
                {
                    skipped++;
                    await WriteSkipAsync(output, summary.Id, "identity has no matching graph node")
                        .ConfigureAwait(false);
                }

                continue;
            }

            IReadOnlyList<DraftRecordFile> manifest;
            DraftRecordFile draftFile;
            string draftText;
            try
            {
                manifest = await draftStore.ReadManifestAsync(summary.Id, cancellationToken)
                    .ConfigureAwait(false);
                draftFile = FindDraftFile(manifest, artifactType);
                draftText = await draftStore
                    .ReadArtifactFileAsync(summary.Id, draftFile, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or ArgumentException)
            {
                skipped++;
                await WriteSkipAsync(output, summary.Id, exception.Message)
                    .ConfigureAwait(false);
                continue;
            }

            string family;
            try
            {
                family = DraftArtifactFamily.For(summary.EpisodeId, artifactType);
            }
            catch (ArgumentException exception)
            {
                skipped++;
                await WriteSkipAsync(output, summary.Id, exception.Message)
                    .ConfigureAwait(false);
                continue;
            }

            var existing = graph.Nodes
                .Where(node => string.Equals(node.RecordId, summary.Id, StringComparison.Ordinal)
                    && string.Equals(
                        node.ArtifactType, artifactType, StringComparison.Ordinal)
                    && string.Equals(
                        node.Ref.ArtifactId, family, StringComparison.Ordinal))
                .ToArray();
            if (existing.Length > 1)
            {
                skipped++;
                await WriteSkipAsync(output, summary.Id, "multiple graph nodes name this record")
                    .ConfigureAwait(false);
                continue;
            }

            if (existing.Length == 1)
            {
                var node = existing[0];
                if (!string.Equals(node.ArtifactType, artifactType, StringComparison.Ordinal)
                    || !string.Equals(
                        node.Ref.ArtifactId, family, StringComparison.Ordinal))
                {
                    skipped++;
                    await WriteSkipAsync(output, summary.Id, "graph node has another family")
                        .ConfigureAwait(false);
                    continue;
                }

                if (node.ContentHash is not null
                    && !string.Equals(
                        node.ContentHash,
                        ArtifactContentHash.OfText(draftText),
                        StringComparison.Ordinal))
                {
                    skipped++;
                    await WriteSkipAsync(output, summary.Id, "graph node content hash differs")
                        .ConfigureAwait(false);
                    continue;
                }

                pendingLinks.Add((summary, node.Ref, artifactType));
                reconciled++;
                await output.WriteLineAsync(
                        $"reconcile {summary.Id} artifact={node.Ref}")
                    .ConfigureAwait(false);
                continue;
            }

            try
            {
                var outlineFile = manifest.FirstOrDefault(file =>
                    string.Equals(file.ArtifactType, ArtifactTypes.Outline, StringComparison.Ordinal)
                    && file.Scene is null);
                var sceneFiles = manifest
                    .Where(file => string.Equals(
                            file.ArtifactType, ArtifactTypes.Scene, StringComparison.Ordinal)
                        && file.Scene is not null)
                    .OrderBy(file => file.Scene)
                    .ToArray();

                ArtifactRef reference;
                if (outlineFile is not null && sceneFiles.Length > 0)
                {
                    try
                    {
                        var outline = await draftStore
                            .ReadArtifactFileAsync(summary.Id, outlineFile, cancellationToken)
                            .ConfigureAwait(false);
                        var scenes = new List<string>(sceneFiles.Length);
                        foreach (var sceneFile in sceneFiles)
                        {
                            scenes.Add(await draftStore
                                .ReadArtifactFileAsync(summary.Id, sceneFile, cancellationToken)
                                .ConfigureAwait(false));
                        }

                        var scope = new DraftRecordScope(
                            stored.Project.Id,
                            summary.EpisodeId,
                            artifactType,
                            summary.ParentArtifactId,
                            summary.ParentArtifactVersion);
                        var candidate = graph.Clone();
                        reference = recorder.AddBackfillArtifacts(
                            candidate,
                            scope,
                            await draftStore.ReadBriefAsync(summary.Id, cancellationToken)
                                .ConfigureAwait(false),
                            draftText,
                            new EpisodeArtifacts { Outline = outline, Scenes = scenes },
                            summary.Id,
                            summary.CreatedAt);
                        graph = candidate;
                    }
                    catch (Exception exception) when (
                        exception is IOException or InvalidDataException or ArgumentException
                        or InvalidOperationException)
                    {
                        await output.WriteLineAsync(
                                $"draft-only {summary.Id}: {exception.Message}")
                            .ConfigureAwait(false);
                        reference = AddDraftOnly(
                            graph, family, artifactType, summary, draftText);
                    }
                }
                else
                {
                    reference = AddDraftOnly(
                        graph, family, artifactType, summary, draftText);
                }

                pendingLinks.Add((summary, reference, artifactType));
                backfilled++;
                await output.WriteLineAsync(
                        $"backfill {summary.Id} artifact={reference}")
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or ArgumentException
                or InvalidOperationException)
            {
                skipped++;
                await WriteSkipAsync(output, summary.Id, exception.Message)
                    .ConfigureAwait(false);
            }
        }

        if (backfilled > 0 && !dryRun)
        {
            await repository
                .SaveAsync(graph, snapshot.Revision, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!dryRun)
        {
            foreach (var (summary, reference, artifactType) in pendingLinks)
            {
                try
                {
                    await draftStore
                        .AttachArtifactAsync(
                            summary.Id,
                            stored.Project.Id,
                            summary.EpisodeId,
                            artifactType,
                            reference,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException or InvalidDataException or ArgumentException
                    or InvalidOperationException or UnauthorizedAccessException)
                {
                    unlinked++;
                    await WriteSkipAsync(
                            output,
                            summary.Id,
                            $"graph node committed but identity attach failed: {exception.Message}")
                        .ConfigureAwait(false);
                }
            }
        }

        await output.WriteLineAsync(
                $"scanned: {scanned.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"already-linked: {alreadyLinked.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"reconciled: {reconciled.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"backfilled: {backfilled.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"skipped: {skipped.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"unlinked: {unlinked.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        return skipped == 0 && unlinked == 0 ? 0 : 3;
    }

    private static async Task<DraftScan> ReadSummariesAsync(
        DraftStore store,
        CancellationToken cancellationToken)
    {
        if (!System.IO.Directory.Exists(store.Directory))
        {
            return new DraftScan(Array.Empty<DraftRecordSummary>(), Array.Empty<DraftScanFailure>());
        }

        var summaries = new List<DraftRecordSummary>();
        var failures = new List<DraftScanFailure>();
        foreach (var path in DraftStore
            .EnumerateRecordFiles(store.Directory)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(store.Directory, path);
            var id = Path.GetDirectoryName(relative);
            if (string.IsNullOrWhiteSpace(id)
                || id.Contains(Path.DirectorySeparatorChar)
                || id.Contains(Path.AltDirectorySeparatorChar))
            {
                failures.Add(new DraftScanFailure(
                    string.IsNullOrWhiteSpace(id) ? relative : id,
                    "record is not directly under the drafts directory"));
                continue;
            }

            try
            {
                var summary = await store.ReadSummaryAsync(id, cancellationToken)
                    .ConfigureAwait(false);
                if (!string.Equals(summary.Id, id, StringComparison.Ordinal))
                {
                    failures.Add(new DraftScanFailure(
                        id,
                        $"record id '{summary.Id}' does not match directory '{id}'"));
                    continue;
                }

                summaries.Add(summary);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or ArgumentException
                or UnauthorizedAccessException)
            {
                failures.Add(new DraftScanFailure(id, exception.Message));
            }
        }

        return new DraftScan(
            summaries
                .OrderBy(summary => summary.CreatedAt)
                .ThenBy(summary => summary.Id, StringComparer.Ordinal)
                .ToArray(),
            failures.OrderBy(failure => failure.RecordId, StringComparer.Ordinal).ToArray());
    }

    private static ArtifactRef AddDraftOnly(
        ArtifactGraph graph,
        string family,
        string artifactType,
        DraftRecordSummary summary,
        string draftText)
    {
        var head = graph.Head(family);
        var reference = new ArtifactRef(family, (head?.Ref.Version ?? 0) + 1);
        graph.AddNode(ArtifactNode.Create(
            graph.ProjectId,
            reference,
            artifactType,
            ArtifactStatus.Draft,
            summary.CreatedAt,
            summary.EpisodeId,
            summary.Id,
            ArtifactContentHash.OfText(draftText)));

        if (head is not null)
        {
            graph.AddEdge(ArtifactEdge.Create(
                graph.ProjectId, reference, head.Ref, ArtifactEdgeRole.Primary));
        }

        if (summary.ParentArtifactId is string parentId
            && summary.ParentArtifactVersion is int parentVersion)
        {
            var parent = new ArtifactRef(parentId, parentVersion);
            var sameFamilyAndNotOlder = string.Equals(
                    parent.ArtifactId, reference.ArtifactId, StringComparison.Ordinal)
                && parent.Version >= reference.Version;
            if (!sameFamilyAndNotOlder && graph.TryGetNode(parent, out _))
            {
                graph.AddEdge(ArtifactEdge.Create(
                    graph.ProjectId,
                    reference,
                    parent,
                    ArtifactEdgeRole.Primary));
            }
        }

        return reference;
    }

    private static DraftRecordFile FindDraftFile(
        IReadOnlyList<DraftRecordFile> manifest,
        string artifactType) =>
        manifest.FirstOrDefault(candidate =>
            string.Equals(candidate.ArtifactType, artifactType, StringComparison.Ordinal)
            && candidate.Scene is null)
        ?? manifest.FirstOrDefault(candidate =>
            string.Equals(candidate.FileName, "draft.md", StringComparison.Ordinal))
        ?? throw new InvalidDataException("record has no draft content file");

    private static Task WriteSkipAsync(TextWriter output, string recordId, string reason) =>
        output.WriteLineAsync($"skip {recordId}: {reason}");

    private sealed record DraftScan(
        IReadOnlyList<DraftRecordSummary> Summaries,
        IReadOnlyList<DraftScanFailure> Failures);

    private sealed record DraftScanFailure(string RecordId, string Reason);
}
