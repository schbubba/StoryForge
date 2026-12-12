using System.Globalization;
using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Music;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Plans and renders an episode's music cues. Cue timing and mood are derived
/// here; synthesis, looping, trimming and loudness normalization stay in the
/// Python service.
/// </summary>
public sealed class MusicCommand
{
    private readonly IInferenceServiceClient _client;
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly TimeProvider _clock;

    public MusicCommand(
        IInferenceServiceClient client,
        ProjectWorkspaceResolver workspaces,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(clock);

        _client = client;
        _workspaces = workspaces;
        _clock = clock;
    }

    /// <summary>Builds and stores the deterministic cue sheet.</summary>
    public async Task<int> PlanAsync(
        string projectId,
        string outlineId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var (outline, plan) = await LoadPlanAsync(
                workspace, outlineId, cancellationToken)
            .ConfigureAwait(false);
        var sheet = CueSheetBuilder.Create(plan);
        var stored = await new MusicCueStore(
                workspace.Project.Directory,
                Path.GetFileName(outline.Directory))
            .SaveSheetAsync(sheet, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"cueSheet={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"cues={sheet.Cues.Count}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"silent={string.Join(",", sheet.SilentSceneIds)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        await output.WriteLineAsync($"outline={outline.OutlineHash}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints the stored cue sheet and any rendered results.</summary>
    public async Task<int> CuesAsync(
        string projectId,
        string outlineId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var (outline, plan) = await LoadPlanAsync(workspace, outlineId, cancellationToken)
            .ConfigureAwait(false);
        var store = new MusicCueStore(
            workspace.Project.Directory, Path.GetFileName(outline.Directory));
        var stored = await store.LoadSheetAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(
            CueSheetBuilder.ScenePlanHash(plan), stored.Sheet.ScenePlanHash,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The stored cue sheet was built from another scene plan; run "
                + "'music plan' again.");
        }

        var results = await store
            .LoadResultsAsync(stored.Hash, cancellationToken)
            .ConfigureAwait(false);
        var byId = results.Stale
            ? new Dictionary<string, MusicCueRecord>(StringComparer.Ordinal)
            : results.Cues.ToDictionary(cue => cue.CueId, StringComparer.Ordinal);
        await output.WriteLineAsync($"cueSheet={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"cues={stored.Sheet.Cues.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"resultsStale={results.Stale.ToString().ToLowerInvariant()}")
            .ConfigureAwait(false);
        foreach (var cue in stored.Sheet.Cues)
        {
            var status = results.Stale
                ? "stale"
                : byId.TryGetValue(cue.Id, out var record) ? record.Status : "planned";
            byId.TryGetValue(cue.Id, out var storedRecord);
            var suffix = storedRecord?.Error is null
                ? string.Empty
                : $" error={storedRecord.Error}";
            await output.WriteLineAsync(
                    $"cue={cue.Id} scene={cue.SceneId} mood={cue.Mood} "
                    + $"start={Number(cue.StartSeconds)} duration={Number(cue.DurationSeconds)} "
                    + $"status={status}{suffix}")
                .ConfigureAwait(false);
        }

        foreach (var scene in stored.Sheet.SilentSceneIds)
        {
            await output.WriteLineAsync($"cue=- scene={scene} mood=none status=silence")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Renders one cue or every cue in the stored sheet.</summary>
    public async Task<int> RenderAsync(
        string projectId,
        string? episodeId,
        string outlineId,
        string? cueId,
        bool allCues,
        string? engine,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var (outline, plan) = await LoadPlanAsync(
                workspace, outlineId, cancellationToken)
            .ConfigureAwait(false);
        var store = new MusicCueStore(
            workspace.Project.Directory, Path.GetFileName(outline.Directory));
        var stored = await store.LoadSheetAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(
            CueSheetBuilder.ScenePlanHash(plan), stored.Sheet.ScenePlanHash,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The stored cue sheet was built from another scene plan; run "
                + "'music plan' again.");
        }

        var artifacts = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));
        var snapshot = await artifacts
            .LoadSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var recordId = Path.GetFileName(outline.Directory);
        var scenes = new Dictionary<string, MusicSceneInput>(StringComparer.Ordinal);
        foreach (var scene in plan.Scenes)
        {
            var family = DraftArtifactFamily.For(
                outline.Scope.EpisodeId,
                $"{ArtifactTypes.Scene}-{scene.Number.ToString(CultureInfo.InvariantCulture)}");
            var node = snapshot.Graph.Versions(family).LastOrDefault(candidate =>
                string.Equals(candidate.RecordId, recordId, StringComparison.Ordinal));
            if (node?.ContentHash is string contentHash)
            {
                scenes[scene.Id] = new MusicSceneInput(
                    scene.Id, node.Ref, contentHash);
            }
        }

        var runner = new ProjectMusicRunner(
            new ProjectMediaRunner(_client, workspace.Project.Directory, _clock),
            workspace.Project.Directory,
            Path.GetFileName(outline.Directory));
        var result = await runner
            .RunAsync(
                stored.Sheet,
                scenes,
                outline.Scope.EpisodeId,
                cueId,
                allCues,
                engine,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"cues={result.Cues.Count}").ConfigureAwait(false);
        foreach (var cue in result.Cues)
        {
            var suffix = cue.Record is null
                ? $" error={cue.Error}"
                : $" engine={cue.Record.Engine} model={cue.Record.ModelId} "
                    + $"licence={cue.Record.Licence} seed={cue.Record.Seed} "
                    + $"path={cue.Record.Path}";
            await output.WriteLineAsync(
                    $"cue={cue.CueId} status={cue.Status}{suffix}")
                .ConfigureAwait(false);
        }

        foreach (var scene in stored.Sheet.SilentSceneIds)
        {
            await output.WriteLineAsync($"cue=- scene={scene} status=silence")
                .ConfigureAwait(false);
        }

        return result.ExitCode;
    }

    private async Task<(StoredEpisodeOutline Outline, EpisodeScenePlan Plan)> LoadPlanAsync(
        ProjectWorkspace workspace,
        string outlineId,
        CancellationToken cancellationToken)
    {
        var store = new DraftStore(
            new DraftStoreOptions { Directory = workspace.DraftsDirectory },
            _clock);
        var outline = await store.LoadOutlineAsync(outlineId, cancellationToken)
            .ConfigureAwait(false);
        if (outline.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(outline.Directory)}' is not approved.");
        }

        var storedPlan = await store.LoadScenePlanAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            storedPlan.Plan.OutlineHash, outline.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored scene plan does not match the outline.");
        }

        return (outline, storedPlan.Plan);
    }

    private static string Number(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
