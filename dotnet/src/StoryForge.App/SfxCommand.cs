using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Episodes;
using StoryForge.Core.Sfx;

namespace StoryForge.App;

/// <summary>
/// Manages the curated sound-effect library, derives explicit placements from a
/// scene plan and resolves them under the project's distribution profile.
/// </summary>
public sealed class SfxCommand
{
    private readonly IInferenceServiceClient _client;
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly TimeProvider _clock;

    public SfxCommand(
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

    /// <summary>Adds or replaces one manifest entry.</summary>
    public async Task<int> AddAsync(
        string projectId,
        SoundEffectAsset asset,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var store = new SfxManifestStore(workspace.Project.Directory);
        var assets = new List<SoundEffectAsset>();
        if (File.Exists(store.ManifestPath))
        {
            assets.AddRange((await store.LoadAsync(cancellationToken).ConfigureAwait(false)).Assets);
        }

        assets.RemoveAll(item => string.Equals(item.Id, asset.Id, StringComparison.Ordinal));
        assets.Add(asset);
        var stored = await store.SaveAsync(assets, cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"manifest={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"assets={stored.Assets.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"revision={stored.Hash}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints every manifest entry.</summary>
    public async Task<int> ListAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var stored = await new SfxManifestStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"manifest={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"revision={stored.Hash}").ConfigureAwait(false);
        foreach (var asset in stored.Assets)
        {
            await output.WriteLineAsync(
                    $"effect={asset.Id} licence={asset.Licence} source={asset.Source} "
                    + $"path={asset.Path}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Validates the manifest and the profile's licence rules.</summary>
    public async Task<int> ValidateAsync(
        string projectId,
        DistributionProfile profile,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var store = new SfxManifestStore(workspace.Project.Directory);
        var stored = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        foreach (var asset in stored.Assets)
        {
            LicencePolicy.EnsureAllowed(asset, profile);
            if (!File.Exists(store.ResolveLibraryPath(asset)))
            {
                throw new InvalidDataException(
                    $"Sound effect '{asset.Id}' is missing its library file '{asset.Path}'.");
            }
        }

        await output.WriteLineAsync(
                $"profile={profile.ToString().ToLowerInvariant()}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"effects={stored.Assets.Count}").ConfigureAwait(false);
        await output.WriteLineAsync("status=ok").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Builds and stores the deterministic placement plan.</summary>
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
        var (outline, plan) = await LoadPlanAsync(workspace, outlineId, cancellationToken)
            .ConfigureAwait(false);
        var manifest = await new SfxManifestStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var placements = SfxPlanBuilder.Create(plan, manifest.Hash);
        var stored = await new SfxPlacementStore(
                workspace.Project.Directory,
                Path.GetFileName(outline.Directory))
            .SavePlanAsync(placements, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"placements={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"effects={placements.Placements.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"manifest={manifest.Hash}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Resolves one placement or every placement to stored audio.</summary>
    public async Task<int> RenderAsync(
        string projectId,
        string? episodeId,
        string outlineId,
        string? placementId,
        bool allPlacements,
        DistributionProfile profile,
        string? generateMissingEngine,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var (outline, plan) = await LoadPlanAsync(workspace, outlineId, cancellationToken)
            .ConfigureAwait(false);
        var store = new SfxPlacementStore(
            workspace.Project.Directory, Path.GetFileName(outline.Directory));
        var storedPlan = await store.LoadPlanAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(
            SfxPlanBuilder.ScenePlanHash(plan),
            storedPlan.Plan.ScenePlanHash,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The stored sound-effect plan was built from another scene plan; "
                + "run 'sfx plan' again.");
        }

        var manifest = await new SfxManifestStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            manifest.Hash, storedPlan.Plan.ManifestHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The sound-effect manifest changed after the plan; run 'sfx plan' again.");
        }

        var artifacts = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));
        var snapshot = await artifacts
            .LoadSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var recordId = Path.GetFileName(outline.Directory);
        var scenes = new Dictionary<string, SfxSceneInput>(StringComparer.Ordinal);
        foreach (var scene in plan.Scenes)
        {
            var node = EpisodeArtifactRecorder.FindSceneNode(
                snapshot.Graph, outline.Scope.EpisodeId, recordId, scene.Number);
            if (node?.ContentHash is string contentHash)
            {
                scenes[scene.Id] = new SfxSceneInput(scene.Id, node.Ref, contentHash);
            }
        }

        var runner = new ProjectSfxRunner(
            new ProjectMediaRunner(_client, workspace.Project.Directory, _clock),
            workspace.Project.Directory,
            workspace.Project.Project.Id,
            recordId,
            _clock);
        var result = await runner
            .RunAsync(
                storedPlan.Plan,
                manifest,
                profile,
                scenes,
                outline.Scope.EpisodeId,
                placementId,
                allPlacements,
                generateMissingEngine,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"effects={result.Outcomes.Count}").ConfigureAwait(false);
        foreach (var outcome in result.Outcomes)
        {
            var suffix = outcome.Record is null
                ? $" error={outcome.Error}"
                : $" licence={outcome.Record.Licence} path={outcome.Record.Path}"
                    + (outcome.Error is null ? string.Empty : $" error={outcome.Error}");
            await output.WriteLineAsync(
                    $"cue={outcome.PlacementId} effect={outcome.EffectId} "
                    + $"status={outcome.Status}{suffix}")
                .ConfigureAwait(false);
        }

        foreach (var scene in storedPlan.Plan.ScenesWithoutEffects)
        {
            await output.WriteLineAsync($"cue=- scene={scene} status=none").ConfigureAwait(false);
        }

        return result.ExitCode;
    }

    /// <summary>Writes and prints the credits for the effects actually used.</summary>
    public async Task<int> CreditsAsync(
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
        var (outline, _) = await LoadPlanAsync(workspace, outlineId, cancellationToken)
            .ConfigureAwait(false);
        var store = new SfxPlacementStore(
            workspace.Project.Directory, Path.GetFileName(outline.Directory));
        var plan = await store.LoadPlanAsync(cancellationToken).ConfigureAwait(false);
        var results = await store
            .LoadResultsAsync(plan.Hash, cancellationToken)
            .ConfigureAwait(false);
        if (results.Stale)
        {
            throw new InvalidDataException(
                "The stored sound-effect results belong to another plan; "
                + "run 'sfx render' again.");
        }

        var manifest = await new SfxManifestStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var assets = manifest.ById();
        var used = results.Results
            .Where(result => result.Status == "placed")
            .Select(result => assets.GetValueOrDefault(result.EffectId))
            .Where(asset => asset is not null)
            .Select(asset => asset!)
            .ToArray();
        var credits = SfxCredits.Render(used);
        var path = Path.Combine(store.DirectoryPath, "credits.md");
        await File.WriteAllTextAsync(path, credits, cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"credits={path}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"effects={used.Select(asset => asset.Id).Distinct(StringComparer.Ordinal).Count()}")
            .ConfigureAwait(false);
        return 0;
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
}
