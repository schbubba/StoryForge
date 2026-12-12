using System.Collections.Concurrent;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Revisions;

namespace StoryForge.App;

/// <summary>
/// Creates revision requests, lists them and applies human decisions. A request
/// generates a complete new artifact version, links it to its target as a
/// primary input, and leaves the target's content untouched.
/// </summary>
public sealed class RevisionCommand
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProjectGates =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly SqliteProjectStore _projects;
    private readonly IArtifactRevisionService _revisions;
    private readonly RevisionStore _store;
    private readonly ProjectArtifactContentReader _content;
    private readonly TimeProvider _clock;
    private readonly Func<StoredProject, IArtifactGraphStore> _graphs;

    public RevisionCommand(
        SqliteProjectStore projects,
        IArtifactRevisionService revisions,
        RevisionStore store,
        ProjectArtifactContentReader content,
        TimeProvider clock,
        Func<StoredProject, IArtifactGraphStore>? graphs = null)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(revisions);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(clock);
        _projects = projects;
        _revisions = revisions;
        _store = store;
        _content = content;
        _clock = clock;
        _graphs = graphs ?? DefaultGraphStore;
    }

    public async Task<int> RequestAsync(
        string projectId,
        string artifactId,
        int version,
        string instruction,
        string author,
        string reason,
        InferenceTarget? inferenceTarget,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var project = await _projects.OpenAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var gate = ProjectGates.GetOrAdd(project.Directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var repository = _graphs(project);
            var initial = await repository.LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var initialTarget = initial.Graph.GetNode(new ArtifactRef(artifactId, version));
            var content = await _content
                .ReadAsync(project.Directory, initialTarget, cancellationToken)
                .ConfigureAwait(false);
            var generated = await _revisions
                .ReviseAsync(
                    initialTarget,
                    content.Text,
                    instruction,
                    reason,
                    inferenceTarget,
                    cancellationToken)
                .ConfigureAwait(false);

            // Generation can be slow; reserve the result version and commit the
            // request under one project-wide lock so a concurrent request or
            // repair cannot choose the same version.
            await using var projectLock = await RevisionStore
                .AcquireProjectLockAsync(project.Directory, cancellationToken)
                .ConfigureAwait(false);
            var snapshot = await repository.LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var target = snapshot.Graph.GetNode(initialTarget.Ref);
            var revisions = await _store.ReadAllAsync(project.Directory, cancellationToken)
                .ConfigureAwait(false);
            var storedVersion = revisions
                .Where(revision => string.Equals(
                    revision.Request.Result.ArtifactId,
                    target.Ref.ArtifactId,
                    StringComparison.Ordinal))
                .Select(revision => revision.Request.Result.Version)
                .DefaultIfEmpty(target.Ref.Version)
                .Max();
            var headVersion = snapshot.Graph.Head(target.Ref.ArtifactId)?.Ref.Version
                ?? target.Ref.Version;
            var resultRef = new ArtifactRef(
                target.Ref.ArtifactId,
                Math.Max(Math.Max(headVersion, target.Ref.Version), storedVersion) + 1);
            var priorApproved = snapshot.Graph
                .Versions(target.Ref.ArtifactId)
                .Where(node => string.Equals(
                    node.Status, ArtifactStatus.Approved, StringComparison.Ordinal))
                .OrderBy(node => node.Ref.Version)
                .LastOrDefault()
                ?.Ref;
            var now = _clock.GetUtcNow();
            var request = RevisionRequest.Create(
                RevisionIds.Create(now),
                project.Project.Id,
                target.Ref,
                resultRef,
                target.ArtifactType,
                target.Status,
                target.EpisodeId,
                instruction,
                author,
                reason,
                now,
                generated.ContentHash,
                generated.Provenance,
                priorApproved);

            await _store
                .WriteAsync(project.Directory, request, generated.Text, cancellationToken)
                .ConfigureAwait(false);
            try
            {
                var graph = snapshot.Graph.Clone();
                graph.AddNode(ArtifactNode.Create(
                    project.Project.Id,
                    resultRef,
                    target.ArtifactType,
                    ArtifactStatus.Draft,
                    now,
                    target.EpisodeId,
                    request.RevisionId,
                    generated.ContentHash));
                graph.AddEdge(ArtifactEdge.Create(
                    project.Project.Id,
                    resultRef,
                    target.Ref,
                    ArtifactEdgeRole.Primary));
                await repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                await _store.DeleteAsync(project.Directory, request.RevisionId)
                    .ConfigureAwait(false);
                throw;
            }

            output.WriteLine(
                $"revision={request.RevisionId} status=generated project={request.ProjectId} "
                + $"target={request.Target} result={request.Result} "
                + $"artifact-type={request.ArtifactType} author={request.Author}");
            output.WriteLine(
                $"prompt={generated.Provenance.PromptVersion} "
                + $"provider={generated.Provenance.ProviderId} "
                + $"model={generated.Provenance.ModelId}");
            return 0;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> ListAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var project = await _projects.OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var revisions = await _store.ReadAllAsync(project.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (revisions.Count == 0)
        {
            output.WriteLine($"project={project.Project.Id} revisions=0");
            return 0;
        }

        foreach (var revision in revisions)
        {
            output.WriteLine(
                $"revision={revision.Request.RevisionId} "
                + $"status={revision.Status.ToString().ToLowerInvariant()} "
                + $"project={revision.Request.ProjectId} "
                + $"target={revision.Request.Target} result={revision.Request.Result} "
                + $"prior-approved={revision.Request.PriorApproved?.ToString() ?? "-"} "
                + $"author={revision.Request.Author} decisions={revision.Decisions.Count} "
                + $"created={revision.Request.CreatedAt:O}");
        }

        return 0;
    }

    public async Task<int> ShowAsync(
        string projectId,
        string revisionId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var project = await _projects.OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var revision = await _store
            .ReadAsync(project.Directory, revisionId, cancellationToken)
            .ConfigureAwait(false);
        var request = revision.Request;

        output.WriteLine($"revision={request.RevisionId}");
        output.WriteLine($"status={revision.Status.ToString().ToLowerInvariant()}");
        output.WriteLine($"project={request.ProjectId}");
        output.WriteLine($"target={request.Target}");
        output.WriteLine($"target-status={request.TargetStatus}");
        output.WriteLine($"prior-approved={request.PriorApproved?.ToString() ?? "-"}");
        output.WriteLine($"result={request.Result}");
        output.WriteLine($"artifact-type={request.ArtifactType}");
        output.WriteLine($"episode={request.EpisodeId ?? "-"}");
        output.WriteLine($"author={request.Author}");
        output.WriteLine($"created={request.CreatedAt:O}");
        output.WriteLine($"instruction={request.Instruction}");
        output.WriteLine($"reason={request.Reason}");
        output.WriteLine(
            $"prompt={request.Provenance.PromptVersion} "
            + $"provider={request.Provenance.ProviderId} "
            + $"model={request.Provenance.ModelId}");
        output.WriteLine($"content-hash={request.ContentHash}");
        output.WriteLine($"words={WordCount(revision.Text)}");
        foreach (var decision in revision.Decisions)
        {
            output.WriteLine(
                $"decision={decision.Decision.ToString().ToLowerInvariant()} "
                + $"reviewer={decision.Reviewer} at={decision.DecidedAt:O} "
                + $"sequence={decision.Sequence} notes={decision.Notes ?? "-"}");
        }

        output.WriteLine();
        output.WriteLine(revision.Text);
        return 0;
    }

    public Task<int> AcceptAsync(
        string projectId,
        string revisionId,
        string reviewer,
        string? notes,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        DecideAsync(
            projectId,
            revisionId,
            RevisionDecisionKind.Accepted,
            reviewer,
            notes,
            output,
            cancellationToken);

    public Task<int> RejectAsync(
        string projectId,
        string revisionId,
        string reviewer,
        string notes,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        DecideAsync(
            projectId,
            revisionId,
            RevisionDecisionKind.Rejected,
            reviewer,
            notes,
            output,
            cancellationToken);

    public Task<int> RollbackAsync(
        string projectId,
        string revisionId,
        string reviewer,
        string? notes,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        DecideAsync(
            projectId,
            revisionId,
            RevisionDecisionKind.RolledBack,
            reviewer,
            notes,
            output,
            cancellationToken);

    /// <summary>
    /// Completes interrupted request and decision commits. Missing revision nodes
    /// are restored from their immutable request files; pending decisions are
    /// reapplied idempotently, saved with the graph, and then committed.
    /// </summary>
    public async Task<int> RepairAsync(
        string projectId,
        TextWriter output,
        bool discardPendingDecision = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var project = await _projects.OpenAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var gate = ProjectGates.GetOrAdd(project.Directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var projectLock = await RevisionStore
                .AcquireProjectLockAsync(project.Directory, cancellationToken)
                .ConfigureAwait(false);
            if (discardPendingDecision)
            {
                await _store
                    .DiscardPendingDecisionAsync(
                        project.Directory, cancellationToken, lockProject: false)
                    .ConfigureAwait(false);
            }

            var store = _graphs(project);
            var snapshot = await store.LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph.Clone();
            var before = graph.Revision();
            var revisions = await _store.ReadAllAsync(project.Directory, cancellationToken)
                .ConfigureAwait(false);
            var repairedRequests = 0;
            var pendingRequests = revisions.ToList();
            while (pendingRequests.Count > 0)
            {
                var progressed = false;
                foreach (var revision in pendingRequests.ToArray())
                {
                    var request = revision.Request;
                    if (graph.TryGetNode(request.Result, out var existing))
                    {
                        if (existing is null
                            || !string.Equals(
                                existing.RecordId,
                                request.RevisionId,
                                StringComparison.Ordinal)
                            || !string.Equals(
                                existing.ContentHash,
                                request.ContentHash,
                                StringComparison.Ordinal))
                        {
                            throw new InvalidDataException(
                                $"Cannot repair revision '{request.RevisionId}': result node "
                                + $"'{request.Result}' does not match the request.");
                        }

                        pendingRequests.Remove(revision);
                        progressed = true;
                        continue;
                    }

                    if (!graph.TryGetNode(request.Target, out _))
                    {
                        continue;
                    }

                    graph.AddNode(ArtifactNode.Create(
                        request.ProjectId,
                        request.Result,
                        request.ArtifactType,
                        ArtifactStatus.Draft,
                        request.CreatedAt,
                        request.EpisodeId,
                        request.RevisionId,
                        request.ContentHash));
                    graph.AddEdge(ArtifactEdge.Create(
                        request.ProjectId,
                        request.Result,
                        request.Target,
                        ArtifactEdgeRole.Primary));
                    pendingRequests.Remove(revision);
                    repairedRequests++;
                    progressed = true;
                }

                if (!progressed)
                {
                    throw new InvalidDataException(
                        $"Cannot repair revision '{pendingRequests[0].Request.RevisionId}': "
                        + $"target '{pendingRequests[0].Request.Target}' is not in the graph.");
                }
            }

            var pending = new List<(StoredRevision Revision, PendingRevisionDecision Decision)>();
            foreach (var revision in revisions)
            {
                var decision = await _store
                    .ReadPendingDecisionAsync(
                        project.Directory, revision.Request.RevisionId, cancellationToken)
                    .ConfigureAwait(false);
                if (decision is null)
                {
                    continue;
                }

                _ = RevisionDecisionPolicy.Apply(revision.Status, decision.Record.Decision);
                pending.Add((revision, decision));
            }

            if (pending.Count == 0)
            {
                var orphan = await _store
                    .ReadPendingDecisionAsync(project.Directory, revisionId: null, cancellationToken)
                    .ConfigureAwait(false);
                if (orphan is not null)
                {
                    throw new InvalidDataException(
                        $"Pending decision belongs to missing revision "
                        + $"'{orphan.Record.RevisionId}'.");
                }
            }

            foreach (var item in pending
                .OrderBy(item => item.Decision.Record.DecidedAt)
                .ThenBy(item => item.Revision.Request.RevisionId, StringComparer.Ordinal))
            {
                ApplyDecision(graph, item.Revision, item.Decision.Record.Decision);
            }

            if (!string.Equals(graph.Revision(), before, StringComparison.Ordinal))
            {
                await store
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var item in pending)
            {
                await _store.CommitDecisionAsync(
                        project.Directory,
                        item.Revision.Request.RevisionId,
                        item.Decision,
                        CancellationToken.None,
                        lockProject: false)
                    .ConfigureAwait(false);
            }

            output.WriteLine(
                $"project={project.Project.Id} repaired-requests={repairedRequests} "
                + $"repaired-decisions={pending.Count}");
            return 0;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<int> DecideAsync(
        string projectId,
        string revisionId,
        RevisionDecisionKind decision,
        string reviewer,
        string? notes,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var project = await _projects.OpenAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var gate = ProjectGates.GetOrAdd(project.Directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var projectLock = await RevisionStore
                .AcquireProjectLockAsync(project.Directory, cancellationToken)
                .ConfigureAwait(false);
            var revision = await _store
                .ReadAsync(project.Directory, revisionId, cancellationToken)
                .ConfigureAwait(false);
            EnsureDecisionAllowed(revision.Status, decision);
            var decidedAt = _clock.GetUtcNow();
            var pending = await _store
                .BeginDecisionAsync(
                    project.Directory,
                    revisionId,
                    decision,
                    reviewer,
                    notes,
                    decidedAt,
                    cancellationToken,
                    lockProject: false)
                .ConfigureAwait(false);
            try
            {
                await MutateGraphAsync(
                        project,
                        graph => ApplyDecision(graph, revision, decision),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                await _store.CancelDecisionAsync(
                        project.Directory,
                        revisionId,
                        CancellationToken.None,
                        lockProject: false)
                    .ConfigureAwait(false);
                throw;
            }

            // If this fails, the pending marker remains and repair completes it.
            var recorded = await _store
                .CommitDecisionAsync(
                    project.Directory,
                    revisionId,
                    pending,
                    CancellationToken.None,
                    lockProject: false)
                .ConfigureAwait(false);

            output.WriteLine(
                $"revision={revisionId} status={recorded.Decision.ToString().ToLowerInvariant()} "
                + $"target={revision.Request.Target} result={revision.Request.Result} "
                + $"reviewer={recorded.Reviewer}");
            if (recorded.Notes is not null)
            {
                output.WriteLine($"notes={recorded.Notes}");
            }

            return 0;
        }
        finally
        {
            gate.Release();
        }
    }

    private static void ApplyDecision(
        ArtifactGraph graph,
        StoredRevision revision,
        RevisionDecisionKind decision)
    {
        var request = revision.Request;
        switch (decision)
        {
            case RevisionDecisionKind.Accepted:
                var approved = graph.Versions(request.Result.ArtifactId)
                    .Where(node => string.Equals(
                        node.Status, ArtifactStatus.Approved, StringComparison.Ordinal))
                    .ToArray();
                if (approved.Length == 1 && approved[0].Ref == request.Result)
                {
                    break;
                }

                foreach (var version in approved)
                {
                    graph.SetStatus(version.Ref, ArtifactStatus.Superseded);
                }

                graph.SetStatus(request.Result, ArtifactStatus.Approved);
                break;
            case RevisionDecisionKind.Rejected:
                graph.SetStatus(request.Result, ArtifactStatus.Rejected);
                break;
            case RevisionDecisionKind.RolledBack:
                var targetStatus = graph.GetNode(request.Target).Status;
                var resultStatus = graph.GetNode(request.Result).Status;
                if (request.PriorApproved is ArtifactRef priorApproved)
                {
                    if (string.Equals(
                            resultStatus, ArtifactStatus.Superseded, StringComparison.Ordinal)
                        && graph.TryGetNode(priorApproved, out var priorNode)
                        && priorNode is not null
                        && string.Equals(
                            priorNode.Status, ArtifactStatus.Approved, StringComparison.Ordinal))
                    {
                        break;
                    }
                }
                else if (string.Equals(
                        resultStatus, ArtifactStatus.Superseded, StringComparison.Ordinal)
                    && string.Equals(
                        targetStatus, request.TargetStatus, StringComparison.Ordinal))
                {
                    break;
                }

                var approvedVersions = graph.Versions(request.Result.ArtifactId)
                    .Where(node => string.Equals(
                        node.Status, ArtifactStatus.Approved, StringComparison.Ordinal))
                    .ToArray();
                if (approvedVersions.Length != 1
                    || approvedVersions[0].Ref != request.Result)
                {
                    throw new InvalidDataException(
                        "Only the currently approved version of this artifact can be rolled back.");
                }

                if (request.PriorApproved is ArtifactRef restoreApproved)
                {
                    _ = graph.GetNode(restoreApproved);
                    graph.SetStatus(request.Result, ArtifactStatus.Superseded);
                    graph.SetStatus(restoreApproved, ArtifactStatus.Approved);
                    break;
                }

                var restorable = string.Equals(
                        targetStatus, request.TargetStatus, StringComparison.Ordinal)
                    || (string.Equals(
                            request.TargetStatus, ArtifactStatus.Approved, StringComparison.Ordinal)
                        && string.Equals(
                            targetStatus, ArtifactStatus.Superseded, StringComparison.Ordinal));
                if (!restorable)
                {
                    throw new InvalidDataException(
                        "The target status changed after the revision request; "
                        + "rollback cannot restore it safely.");
                }

                graph.SetStatus(request.Result, ArtifactStatus.Superseded);
                graph.SetStatus(request.Target, request.TargetStatus);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(decision));
        }
    }

    private static void EnsureDecisionAllowed(
        RevisionStatus status,
        RevisionDecisionKind decision)
    {
        if (!RevisionDecisionPolicy.CanApply(status, decision))
        {
            throw new InvalidDataException(
                $"Revision is {status.ToString().ToLowerInvariant()} and cannot be "
                + $"{decision.ToString().ToLowerInvariant()}.");
        }
    }

    private async Task MutateGraphAsync(
        StoredProject project,
        Action<ArtifactGraph> mutate,
        CancellationToken cancellationToken)
    {
        var repository = _graphs(project);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var snapshot = await repository.LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph.Clone();
            mutate(graph);
            try
            {
                await repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (ArtifactGraphConflictException) when (attempt < 2)
            {
                // Reload and reapply the status change against the new revision.
            }
        }
    }

    private static IArtifactGraphStore DefaultGraphStore(StoredProject project) =>
        new ArtifactGraphRepository(new ProjectDatabase(project.Directory));

    private static int WordCount(string text) => text.Split(
        (char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}
