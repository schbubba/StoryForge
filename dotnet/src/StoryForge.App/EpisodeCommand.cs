using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Context;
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

    public EpisodeCommand(
        IEpisodeOutlineService outlines,
        TimeProvider clock,
        ProjectWorkspaceResolver? workspaces = null,
        EpisodeContextProvider? contexts = null)
    {
        ArgumentNullException.ThrowIfNull(outlines);
        ArgumentNullException.ThrowIfNull(clock);

        _outlines = outlines;
        _clock = clock;
        _workspaces = workspaces;
        _contexts = contexts;
    }

    /// <summary>Generates and stores a draft outline.</summary>
    public async Task<int> OutlineAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        DraftStore store,
        DraftRecordScope scope,
        EpisodeContextBundle? context,
        TextWriter output,
        CancellationToken cancellationToken = default)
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
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store
            .ApproveOutlineAsync(id, Approver(approver), notes, cancellationToken)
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
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var outline = await store
            .RejectOutlineAsync(id, Approver(approver), notes, cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync("status=rejected").ConfigureAwait(false);
        await output.WriteLineAsync($"approver={outline.Review.Approver}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Derives and stores a scene plan. A draft or rejected outline is refused.
    /// </summary>
    public async Task<int> PlanAsync(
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
                $"Outline '{Path.GetFileName(outline.Directory)}' is "
                + $"{outline.Review.Status.ToString().ToLowerInvariant()}; approve it "
                + "before generating a scene plan.");
        }

        var characterIds = outline.AllowedCharacterIds
            .ToHashSet(StringComparer.Ordinal);
        var locationIds = outline.AllowedLocationIds
            .ToHashSet(StringComparer.Ordinal);
        var propIds = outline.AllowedProps
            .ToHashSet(StringComparer.Ordinal);

        // The stored id snapshot records what was available when the outline was
        // written. Re-resolve the current project context before planning so a
        // character or location removed after approval is rejected here too.
        if (outline.Scope.ProjectId is string projectId
            && outline.Scope.EpisodeId is string episodeId)
        {
            if (_workspaces is null || _contexts is null)
            {
                throw new InvalidOperationException(
                    "Project context support is not configured for this episode command.");
            }

            var workspace = await _workspaces
                .ResolveAsync(projectId, episodeId, forWriting: false, cancellationToken)
                .ConfigureAwait(false);
            if (workspace.Episode is not null)
            {
                var context = await _contexts
                    .LoadAsync(outline.Brief, projectId, workspace.Episode, cancellationToken)
                    .ConfigureAwait(false);
                characterIds = context.Characters
                    .Select(item => item.Character.Id)
                    .ToHashSet(StringComparer.Ordinal);
                locationIds = context.Locations
                    .Select(item => item.Location.Id)
                    .ToHashSet(StringComparer.Ordinal);
                propIds = context.Locations
                    .SelectMany(item => item.Location.Props)
                    .ToHashSet(StringComparer.Ordinal);
            }
        }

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

        await output.WriteLineAsync($"outline={outline.Directory}").ConfigureAwait(false);
        await output.WriteLineAsync($"scenePlan={stored.PlanPath}").ConfigureAwait(false);
        await output.WriteLineAsync($"scenes={plan.Scenes.Count}").ConfigureAwait(false);
        return 0;
    }

    private static string Approver(string? approver) =>
        string.IsNullOrWhiteSpace(approver) ? "local" : approver.Trim();
}
