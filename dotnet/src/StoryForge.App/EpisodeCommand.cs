using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Context;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>
/// Drives the outline-first workflow: generate and review an outline, then
/// derive a deterministic scene plan from the approved outline.
/// </summary>
public sealed class EpisodeCommand
{
    private readonly IEpisodeOutlineService _outlines;
    private readonly TimeProvider _clock;
    private readonly ProjectWorkspaceResolver? _workspaces;
    private readonly EpisodeContextProvider? _contexts;
    private readonly IEpisodeDraftingService? _drafting;
    private readonly DraftLinter _linter;

    public EpisodeCommand(
        IEpisodeOutlineService outlines,
        TimeProvider clock,
        ProjectWorkspaceResolver? workspaces = null,
        EpisodeContextProvider? contexts = null,
        IEpisodeDraftingService? drafting = null,
        DraftLinter? linter = null)
    {
        ArgumentNullException.ThrowIfNull(outlines);
        ArgumentNullException.ThrowIfNull(clock);

        _outlines = outlines;
        _clock = clock;
        _workspaces = workspaces;
        _contexts = contexts;
        _drafting = drafting;
        _linter = linter ?? new DraftLinter();
    }

    /// <summary>Generates and stores a draft outline.</summary>
    public async Task<int> OutlineAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        DraftStore store,
        DraftRecordScope scope,
        EpisodeContextBundle? context,
        TextWriter output,
        CancellationToken cancellationToken = default,
        IArtifactGraphStore? artifacts = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(output);

        var stage = await _outlines
            .GenerateAsync(brief, target, context, cancellationToken)
            .ConfigureAwait(false);
        var stored = await store
            .SaveOutlineStageAsync(
                brief,
                stage.Outline,
                OutlineReview.Draft,
                stage.Provenance,
                scope,
                stage.AllowedCharacterIds,
                stage.AllowedLocationIds,
                stage.AllowedProps,
                cancellationToken)
            .ConfigureAwait(false);
        if (artifacts is not null && scope.ProjectId is string projectId)
        {
            await new EpisodeArtifactRecorder(artifacts, _clock)
                .RecordOutlineAsync(projectId, scope, stored, cancellationToken)
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync($"outline={stored.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync("status=draft").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints one outline and its review state.</summary>
    public async Task<int> ShowAsync(
        string id,
        DraftStore store,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store.LoadOutlineAsync(id, cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"status={outline.Review.Status.ToString().ToLowerInvariant()}")
            .ConfigureAwait(false);
        if (outline.Review.Approver is not null)
        {
            await output.WriteLineAsync($"approver={outline.Review.Approver}")
                .ConfigureAwait(false);
        }

        if (outline.Review.DecidedAt is DateTimeOffset decidedAt)
        {
            await output.WriteLineAsync($"decidedAt={decidedAt:O}")
                .ConfigureAwait(false);
        }

        if (outline.Review.Notes is not null)
        {
            await output.WriteLineAsync($"notes={outline.Review.Notes}")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(outline.Outline.RenderMarkdown())
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>Approves a draft outline and prints its durable state.</summary>
    public async Task<int> ApproveAsync(
        string id,
        string? approver,
        string? notes,
        DraftStore store,
        TextWriter output,
        CancellationToken cancellationToken = default,
        IArtifactGraphStore? artifacts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store
            .ApproveOutlineAsync(id, Approver(approver), notes, cancellationToken)
            .ConfigureAwait(false);
        await SetOutlineStatusAsync(
                artifacts, outline, ArtifactStatus.Approved, cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync("status=approved").ConfigureAwait(false);
        await output.WriteLineAsync($"approver={outline.Review.Approver}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>Rejects an outline without overwriting it.</summary>
    public async Task<int> RejectAsync(
        string id,
        string? approver,
        string? notes,
        DraftStore store,
        TextWriter output,
        CancellationToken cancellationToken = default,
        IArtifactGraphStore? artifacts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store
            .RejectOutlineAsync(id, Approver(approver), notes, cancellationToken)
            .ConfigureAwait(false);
        await SetOutlineStatusAsync(
                artifacts, outline, ArtifactStatus.Rejected, cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync("status=rejected").ConfigureAwait(false);
        await output.WriteLineAsync($"approver={outline.Review.Approver}")
            .ConfigureAwait(false);
        return 0;
    }

    private async Task SetOutlineStatusAsync(
        IArtifactGraphStore? artifacts,
        StoredEpisodeOutline outline,
        string status,
        CancellationToken cancellationToken)
    {
        if (artifacts is not null && outline.Scope.ProjectId is string projectId)
        {
            await new EpisodeArtifactRecorder(artifacts, _clock)
                .SetOutlineStatusAsync(
                    projectId, outline.Scope, outline, status, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Derives and stores a scene plan. A draft or rejected outline is refused.
    /// </summary>
    public async Task<int> PlanAsync(
        string id,
        DraftStore store,
        TextWriter output,
        CancellationToken cancellationToken = default,
        IArtifactGraphStore? artifacts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store.LoadOutlineAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (outline.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(outline.Directory)}' is "
                + $"{outline.Review.Status.ToString().ToLowerInvariant()}; approve it "
                + "before generating a scene plan.");
        }

        // The stored id snapshot records what was available when the outline was
        // written. Re-resolve the current project context before planning so a
        // character or location removed after approval is rejected here too.
        var context = await LoadContextAsync(outline, cancellationToken)
            .ConfigureAwait(false);
        var characterIds = context?.Characters
            .Select(item => item.Character.Id)
            .ToHashSet(StringComparer.Ordinal)
            ?? outline.AllowedCharacterIds.ToHashSet(StringComparer.Ordinal);
        var locationIds = context?.Locations
            .Select(item => item.Location.Id)
            .ToHashSet(StringComparer.Ordinal)
            ?? outline.AllowedLocationIds.ToHashSet(StringComparer.Ordinal);
        var propIds = context?.Locations
            .SelectMany(item => item.Location.Props)
            .ToHashSet(StringComparer.Ordinal)
            ?? outline.AllowedProps.ToHashSet(StringComparer.Ordinal);

        var plan = EpisodeScenePlanBuilder.Create(
            outline.Outline,
            outline.Brief,
            characterIds,
            locationIds,
            propIds);
        var provenance = GenerationStageProvenance.ForDeterministic(
            GenerationStageKind.ScenePlan,
            EpisodePromptBuilder.ScenePlanVersion,
            ArtifactContentHash.OfText(plan.RenderMarkdown()),
            _clock.GetUtcNow(),
            new[] { ArtifactTypes.ScenePlan });

        var stored = await store
            .SaveScenePlanAsync(outline, plan, provenance, cancellationToken)
            .ConfigureAwait(false);
        if (artifacts is not null
            && outline.Scope.ProjectId is string projectId)
        {
            await new EpisodeArtifactRecorder(artifacts, _clock)
                .RecordPlanAsync(
                    projectId, outline.Scope, outline, plan, cancellationToken)
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync($"scenePlan={stored.PlanPath}").ConfigureAwait(false);
        await output.WriteLineAsync($"scenes={plan.Scenes.Count}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Generates missing scenes in plan order, or regenerates one selected scene.
    /// Completed scenes are skipped, so a later failure never discards them.
    /// </summary>
    public async Task<int> GenerateAsync(
        string id,
        string? sceneId,
        InferenceTarget target,
        DraftStore store,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        if (_drafting is null)
        {
            throw new InvalidOperationException(
                "Scene generation support is not configured for this episode command.");
        }

        var outline = await store.LoadOutlineAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (outline.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(outline.Directory)}' is "
                + $"{outline.Review.Status.ToString().ToLowerInvariant()}; approve it "
                + "before generating scenes.");
        }

        var storedPlan = await store.LoadScenePlanAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            storedPlan.Plan.OutlineHash, outline.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored scene plan does not match the outline.");
        }

        var planned = storedPlan.Plan.Scenes;
        if (sceneId is not null
            && !planned.Any(scene => string.Equals(scene.Id, sceneId, StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                $"Scene '{sceneId}' is not part of the stored scene plan.");
        }

        var context = await LoadContextAsync(outline, cancellationToken)
            .ConfigureAwait(false);
        var existing = (await store.LoadScenesAsync(outline.Directory, cancellationToken)
                .ConfigureAwait(false))
            .ToDictionary(scene => scene.SceneId, scene => scene.Text, StringComparer.Ordinal);

        for (var index = 0; index < planned.Count; index++)
        {
            var scene = planned[index];
            if (sceneId is not null
                && !string.Equals(scene.Id, sceneId, StringComparison.Ordinal))
            {
                continue;
            }

            if (sceneId is null && existing.ContainsKey(scene.Id))
            {
                await output.WriteLineAsync(
                        $"scene={scene.Id} status=skipped")
                    .ConfigureAwait(false);
                continue;
            }

            var previousScenes = planned
                .Take(index)
                .Select(item => existing.GetValueOrDefault(item.Id))
                .Where(text => text is not null)
                .Select(text => text!)
                .ToArray();
            var draft = await CollectSceneAsync(
                    _drafting.DraftSceneAsync(
                        outline.Brief,
                        storedPlan.Plan,
                        scene,
                        previousScenes,
                        target,
                        context,
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            if (draft is null)
            {
                throw new InvalidDataException(
                    $"Scene '{scene.Id}' ended without a completed draft.");
            }

            if (draft.FinishReason == InferencePlatform.Contracts.Models.FinishReason.Length)
            {
                throw new InvalidDataException(
                    $"Scene '{scene.Id}' stopped at the token limit; retry it with "
                    + $"'episode generate --id {id} --scene {scene.Id}'.");
            }

            var provenance = GenerationStageProvenance.ForCompletedStage(
                GenerationStageKind.SceneGeneration,
                draft,
                EpisodePromptBuilder.SceneVersion,
                new[] { ArtifactTypes.Scene });
            var stored = await store
                .SaveSceneAsync(outline, scene, draft, provenance, cancellationToken)
                .ConfigureAwait(false);
            existing[scene.Id] = stored.Text;

            await output.WriteLineAsync(
                    $"scene={scene.Id} status=generated words={stored.WordCount}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// Assembles every generated scene in plan order. Missing scenes, failed
    /// scenes, and an unapproved outline block assembly with a clear error.
    /// </summary>
    public async Task<int> AssembleAsync(
        string id,
        DraftStore store,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store.LoadOutlineAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (outline.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(outline.Directory)}' is not approved.");
        }

        var storedPlan = await store.LoadScenePlanAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            storedPlan.Plan.OutlineHash, outline.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored scene plan does not match the outline.");
        }

        var scenes = await store.LoadScenesAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        var assembly = EpisodeAssembler.Assemble(
            outline.Brief,
            storedPlan.Plan,
            scenes.Select(scene => new EpisodeSceneText(
                    scene.SceneId,
                    scene.Number,
                    scene.Text,
                    scene.Provenance.FinishReason))
                .ToArray(),
            _linter);

        var provenance = GenerationStageProvenance.ForDeterministic(
            GenerationStageKind.Assembly,
            EpisodePromptBuilder.AssemblyVersion,
            assembly.ContentHash,
            _clock.GetUtcNow(),
            new[] { ArtifactTypes.EpisodeDraft });
        var stored = await store
            .SaveAssemblyAsync(outline, storedPlan.Plan, assembly, provenance, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"draft={stored.DraftPath}").ConfigureAwait(false);
        await output.WriteLineAsync($"words={assembly.WordCount}").ConfigureAwait(false);
        await output.WriteLineAsync($"findings={assembly.Findings.Count}")
            .ConfigureAwait(false);
        foreach (var finding in assembly.Findings)
        {
            await output.WriteLineAsync(
                    $"finding={(finding.SceneId ?? "episode")} "
                    + $"{finding.Severity.ToString().ToLowerInvariant()} "
                    + $"{finding.Code}: {finding.Message}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<EpisodeContextBundle?> LoadContextAsync(
        StoredEpisodeOutline outline,
        CancellationToken cancellationToken)
    {
        if (outline.Scope.ProjectId is not string projectId
            || outline.Scope.EpisodeId is not string episodeId)
        {
            return null;
        }

        if (_workspaces is null || _contexts is null)
        {
            throw new InvalidOperationException(
                "Project context support is not configured for this episode command.");
        }

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        return workspace.Episode is null
            ? null
            : await _contexts
                .LoadAsync(outline.Brief, projectId, workspace.Episode, cancellationToken)
                .ConfigureAwait(false);
    }

    private static async Task<EpisodeDraft?> CollectSceneAsync(
        IAsyncEnumerable<EpisodeDraftEvent> events,
        CancellationToken cancellationToken)
    {
        EpisodeDraft? draft = null;
        await foreach (var item in events
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            if (item is EpisodeDraftCompleted completed)
            {
                draft = completed.Draft;
            }
        }

        return draft;
    }

    private static string Approver(string? approver) =>
        string.IsNullOrWhiteSpace(approver) ? "local" : approver.Trim();
}
