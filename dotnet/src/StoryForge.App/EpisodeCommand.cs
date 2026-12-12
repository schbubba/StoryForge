using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Shots;
using StoryForge.ShortDrama.Artifacts;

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
    private readonly IInferenceServiceClient? _inference;

    public EpisodeCommand(
        IEpisodeOutlineService outlines,
        TimeProvider clock,
        ProjectWorkspaceResolver? workspaces = null,
        EpisodeContextProvider? contexts = null,
        IEpisodeDraftingService? drafting = null,
        DraftLinter? linter = null,
        IInferenceServiceClient? inference = null)
    {
        ArgumentNullException.ThrowIfNull(outlines);
        ArgumentNullException.ThrowIfNull(clock);

        _outlines = outlines;
        _clock = clock;
        _workspaces = workspaces;
        _contexts = contexts;
        _drafting = drafting;
        _linter = linter ?? new DraftLinter();
        _inference = inference;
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
    /// Derives and stores a deterministic shot list from the approved scene plan.
    /// The project's style bible is required, and the scene plan must already be
    /// recorded in the project graph.
    /// </summary>
    public async Task<int> PlanShotsAsync(
        string id,
        ProjectWorkspace workspace,
        DraftStore store,
        IArtifactGraphStore artifacts,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(output);

        var (outline, scenePlan) = await LoadShotsSourceAsync(id, store, cancellationToken)
            .ConfigureAwait(false);
        var style = await new StyleBibleStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var plan = ShotPlanBuilder.Create(scenePlan.Plan, style.Bible);
        var scenePlanRef = await FindScenePlanRefAsync(
                artifacts, outline, scenePlan.Plan, cancellationToken)
            .ConfigureAwait(false);
        var stored = await new ShotPlanStore()
            .SaveAsync(outline.Directory, plan, cancellationToken)
            .ConfigureAwait(false);

        await new ShotPlanRecorder(artifacts, _clock)
            .RecordAsync(
                workspace.Project.Project.Id,
                workspace.Episode?.Id,
                Path.GetFileName(outline.Directory),
                plan,
                scenePlan.Plan,
                scenePlanRef,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync($"shotPlan={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"shots={plan.Shots.Count}").ConfigureAwait(false);
        var references = plan.Shots.Sum(shot => shot.ReferenceImagePaths.Count);
        if (references > 0)
        {
            await output.WriteLineAsync($"references={references}").ConfigureAwait(false);
            await output.WriteLineAsync(
                    "referencesNote=recorded only; no engine reads them")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync($"planHash={plan.Hash()}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Generates one still per planned shot, or one selected shot. A failed shot
    /// is reported with its id and does not stop the rest of the list.
    /// </summary>
    public async Task<int> GenerateStillsAsync(
        string id,
        ProjectWorkspace workspace,
        DraftStore store,
        IArtifactGraphStore artifacts,
        string? shotId,
        bool allShots,
        string? engine,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(output);

        if (_inference is null)
        {
            throw new InvalidOperationException(
                "Media generation support is not configured for this episode command.");
        }

        var (outline, scenePlan) = await LoadShotsSourceAsync(id, store, cancellationToken)
            .ConfigureAwait(false);
        var style = await new StyleBibleStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var storedShots = await new ShotPlanStore()
            .LoadAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            storedShots.Plan.ScenePlanHash,
            ShotPlanBuilder.ScenePlanHash(scenePlan.Plan),
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The stored shot plan was built from another scene plan; run "
                + "'episode shots plan' again.");
        }

        if (!string.Equals(
            storedShots.Plan.StyleBibleHash, style.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The style bible changed after the shot plan was written; run "
                + "'episode shots plan' again.");
        }

        var scenePlanRef = await FindScenePlanRefAsync(
                artifacts, outline, scenePlan.Plan, cancellationToken)
            .ConfigureAwait(false);
        var recorded = await new ShotPlanRecorder(artifacts, _clock)
            .RecordAsync(
                workspace.Project.Project.Id,
                workspace.Episode?.Id,
                Path.GetFileName(outline.Directory),
                storedShots.Plan,
                scenePlan.Plan,
                scenePlanRef,
                cancellationToken)
            .ConfigureAwait(false);

        var result = await new ProjectStillsRunner(
                _inference,
                workspace.Project.Directory,
                _clock)
            .RunAsync(
                storedShots.Plan,
                style.Bible,
                recorded,
                workspace.Episode?.Id,
                shotId,
                allShots,
                engine,
                cancellationToken)
            .ConfigureAwait(false);

        foreach (var shot in result.Shots)
        {
            var line = $"shot={shot.ShotId} status={shot.Status}";
            if (shot.Run?.ResultPath is string resultPath)
            {
                line += $" result={resultPath}";
            }

            if (shot.Error is not null)
            {
                line += $" error={shot.Error}";
            }

            await output.WriteLineAsync(line).ConfigureAwait(false);
        }

        return result.FailedCount == 0 ? 0 : 3;
    }

    /// <summary>
    /// Sets the project's style bible, or prints the stored one when no field is
    /// given. Missing fields are taken from the stored bible.
    /// </summary>
    public async Task<int> StyleAsync(
        ProjectWorkspace workspace,
        string? visualStyle,
        string? palette,
        string? era,
        string? aspectRatio,
        IReadOnlyList<string> references,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(output);

        var store = new StyleBibleStore(workspace.Project.Directory);
        var existing = store.Exists()
            ? (await store.LoadAsync(cancellationToken).ConfigureAwait(false)).Bible
            : null;
        var setting = visualStyle is not null
            || palette is not null
            || era is not null
            || aspectRatio is not null
            || references.Count > 0;

        if (!setting)
        {
            var stored = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            await WriteStyleAsync(stored, output).ConfigureAwait(false);
            return 0;
        }

        var bible = new ProjectStyleBible
        {
            VisualStyle = visualStyle ?? existing?.VisualStyle
                ?? throw new InvalidDataException(
                    "Option '--style' is required when no style bible exists."),
            Palette = palette ?? existing?.Palette
                ?? throw new InvalidDataException(
                    "Option '--palette' is required when no style bible exists."),
            Era = era ?? existing?.Era
                ?? throw new InvalidDataException(
                    "Option '--era' is required when no style bible exists."),
            AspectRatio = aspectRatio ?? existing?.AspectRatio
                ?? throw new InvalidDataException(
                    "Option '--aspect' is required when no style bible exists."),
            CharacterReferences = references.Count > 0
                ? references.Select(ParseReference).ToArray()
                : existing?.CharacterReferences ?? Array.Empty<CharacterReference>(),
        };

        var saved = await store.SaveAsync(bible, cancellationToken).ConfigureAwait(false);
        await WriteStyleAsync(saved, output).ConfigureAwait(false);
        return 0;
    }

    private static async Task WriteStyleAsync(StoredStyleBible stored, TextWriter output)
    {
        await output.WriteLineAsync($"styleBible={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        await output.WriteLineAsync($"visualStyle={stored.Bible.VisualStyle}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"palette={stored.Bible.Palette}").ConfigureAwait(false);
        await output.WriteLineAsync($"era={stored.Bible.Era}").ConfigureAwait(false);
        await output.WriteLineAsync($"aspectRatio={stored.Bible.AspectRatio}")
            .ConfigureAwait(false);
        foreach (var reference in stored.Bible.CharacterReferences)
        {
            await output.WriteLineAsync(
                    $"reference={reference.CharacterId}:{reference.ImagePath}")
                .ConfigureAwait(false);
        }
    }

    private static CharacterReference ParseReference(string value)
    {
        var separator = value.IndexOf('=', StringComparison.Ordinal);
        if (separator <= 0 || separator == value.Length - 1)
        {
            throw new InvalidDataException(
                $"Reference '{value}' must be '<character-id>=<project-relative-path>'.");
        }

        return new CharacterReference
        {
            CharacterId = value[..separator].Trim(),
            ImagePath = value[(separator + 1)..].Trim(),
        };
    }

    private static async Task<(StoredEpisodeOutline Outline, StoredEpisodeScenePlan ScenePlan)>
        LoadShotsSourceAsync(
            string id,
            DraftStore store,
            CancellationToken cancellationToken)
    {
        var outline = await store.LoadOutlineAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (outline.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(outline.Directory)}' is "
                + $"{outline.Review.Status.ToString().ToLowerInvariant()}; approve it "
                + "before planning shots.");
        }

        var scenePlan = await store.LoadScenePlanAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            scenePlan.Plan.OutlineHash, outline.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored scene plan does not match the outline.");
        }

        return (outline, scenePlan);
    }

    private static async Task<ArtifactRef> FindScenePlanRefAsync(
        IArtifactGraphStore artifacts,
        StoredEpisodeOutline outline,
        EpisodeScenePlan plan,
        CancellationToken cancellationToken)
    {
        var snapshot = await artifacts.LoadSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var recordId = Path.GetFileName(outline.Directory);
        var hash = ShotPlanBuilder.ScenePlanHash(plan);
        var node = snapshot.Graph.Nodes.FirstOrDefault(candidate =>
            string.Equals(candidate.ArtifactType, ArtifactTypes.ScenePlan, StringComparison.Ordinal)
            && string.Equals(candidate.RecordId, recordId, StringComparison.Ordinal)
            && string.Equals(candidate.ContentHash, hash, StringComparison.Ordinal));

        return node?.Ref
            ?? throw new InvalidDataException(
                "The scene plan is not recorded in the project graph; run "
                + "'episode plan --project <id>' first.");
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
        CancellationToken cancellationToken = default,
        IArtifactGraphStore? artifacts = null)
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

        var storedPlan = await store.LoadScenePlanAtAsync(outline.Directory, cancellationToken)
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
        var existing = (await store.LoadScenesAtAsync(outline.Directory, cancellationToken)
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
            if (artifacts is not null
                && outline.Scope.ProjectId is string projectId)
            {
                await new EpisodeArtifactRecorder(artifacts, _clock)
                    .RecordSceneAsync(
                        projectId,
                        outline.Scope,
                        outline,
                        storedPlan.Plan,
                        scene,
                        stored.Text,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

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

        var storedPlan = await store.LoadScenePlanAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(
            storedPlan.Plan.OutlineHash, outline.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored scene plan does not match the outline.");
        }

        var scenes = await store.LoadScenesAtAsync(outline.Directory, cancellationToken)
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
