using System.Security.Cryptography;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Sfx;

namespace StoryForge.App.Storage.Projects;

/// <summary>A scene's graph version and hash, used for effect lineage.</summary>
public sealed record SfxSceneInput(string SceneId, ArtifactRef Ref, string ContentHash);

/// <summary>The durable outcome of one placement.</summary>
public sealed record SfxOutcome(
    string PlacementId,
    string EffectId,
    string SceneId,
    string Status,
    SfxResultRecord? Record = null,
    string? Error = null);

/// <summary>Every requested placement's outcome.</summary>
public sealed record SfxRunResult(
    IReadOnlyList<SfxOutcome> Outcomes,
    string? CreditError = null)
{
    public int FailedCount => Outcomes.Count(outcome => outcome.Status == "failed");

    public int InvalidCount => Outcomes.Count(outcome => outcome.Status == "invalid");

    /// <summary>3 for invalid data, 4 for a service failure, otherwise 0.</summary>
    public int ExitCode => InvalidCount > 0 ? 3 : FailedCount > 0 ? 4 : 0;
}

/// <summary>
/// Resolves explicit sound-effect placements against the curated manifest,
/// enforces the distribution profile, copies library files into project media
/// and records scene lineage. No audio is decoded, edited or mixed here.
/// </summary>
public sealed class ProjectSfxRunner
{
    /// <summary>
    /// Length requested for a generated effect whose marker does not name one.
    /// The value is recorded in the result and sent to the engine.
    /// </summary>
    public const double DefaultGeneratedDurationSeconds = 2.0;

    private const int MaxAttempts = 3;

    private readonly ProjectMediaRunner _media;
    private readonly MediaArtifactStore _assets;
    private readonly SfxManifestStore _manifestStore;
    private readonly SfxPlacementStore _store;
    private readonly string _projectDirectory;
    private readonly string _projectId;
    private readonly TimeProvider _clock;

    public ProjectSfxRunner(
        ProjectMediaRunner media,
        string projectDirectory,
        string projectId,
        string scopeId,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentNullException.ThrowIfNull(clock);

        _media = media;
        _assets = new MediaArtifactStore(clock);
        _manifestStore = new SfxManifestStore(projectDirectory);
        _store = new SfxPlacementStore(projectDirectory, scopeId);
        _projectDirectory = projectDirectory;
        _projectId = projectId;
        _clock = clock;
    }

    /// <summary>Resolves one placement or every placement in the plan.</summary>
    /// <exception cref="InvalidDataException">
    /// No selection was made or the selected placement is absent.
    /// </exception>
    public async Task<SfxRunResult> RunAsync(
        SfxPlan plan,
        StoredSfxManifest manifest,
        DistributionProfile profile,
        IReadOnlyDictionary<string, SfxSceneInput> sceneRefs,
        string? episodeId,
        string? placementId,
        bool allPlacements,
        string? generateMissingEngine,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(sceneRefs);

        if (!allPlacements && string.IsNullOrWhiteSpace(placementId))
        {
            throw new InvalidDataException(
                "Select one effect or all effects before rendering sound.");
        }

        if (!string.Equals(plan.ManifestHash, manifest.Hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The sound-effect plan was built from another manifest revision; "
                + "run 'sfx plan' again.");
        }

        var selected = plan.Placements;
        if (!string.IsNullOrWhiteSpace(placementId))
        {
            selected = plan.Placements
                .Where(placement => string.Equals(
                    placement.Id, placementId.Trim(), StringComparison.Ordinal))
                .ToArray();
            if (selected.Count == 0)
            {
                throw new InvalidDataException(
                    $"Effect '{placementId}' is not part of the stored sound-effect plan.");
            }
        }

        var assets = manifest.ById();
        var stored = await _store.LoadResultsAsync(plan.Hash(), cancellationToken)
            .ConfigureAwait(false);
        var existing = stored.Stale
            ? new Dictionary<string, SfxResultRecord>(StringComparer.Ordinal)
            : stored.Results.ToDictionary(item => item.PlacementId, StringComparer.Ordinal);
        var placements = new List<SfxOutcome>(selected.Count);

        foreach (var placement in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await ResolveAsync(
                    placement,
                    assets,
                    profile,
                    sceneRefs,
                    episodeId,
                    generateMissingEngine,
                    plan.Hash(),
                    cancellationToken)
                .ConfigureAwait(false);
            if (outcome.Record is not null)
            {
                existing[placement.Id] = outcome.Record;
            }

            placements.Add(outcome);
        }

        try
        {
            await _store.SaveResultsAsync(plan.Hash(), existing.Values, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // The results did not land, so the placements did not land either.
            for (var index = 0; index < placements.Count; index++)
            {
                if (placements[index].Status is "placed")
                {
                    placements[index] = placements[index] with
                    {
                        Status = "failed",
                        Error = $"Sound-effect result storage failed: {exception.Message}",
                    };
                }
            }

            return new SfxRunResult(placements);
        }

        string? creditError = null;
        try
        {
            await WriteCreditsAsync(existing.Values, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // results.json already holds the placed rows, so a credit failure is a
            // warning, not a reason to report the placements as failures.
            creditError = exception.Message;
        }

        return new SfxRunResult(placements, creditError);
    }

    private async Task<SfxOutcome> ResolveAsync(
        SfxPlacement placement,
        IReadOnlyDictionary<string, SoundEffectAsset> assets,
        DistributionProfile profile,
        IReadOnlyDictionary<string, SfxSceneInput> sceneRefs,
        string? episodeId,
        string? generateMissingEngine,
        string planHash,
        CancellationToken cancellationToken)
    {
        if (!assets.TryGetValue(placement.EffectId, out var asset))
        {
            if (string.IsNullOrWhiteSpace(generateMissingEngine))
            {
                return new SfxOutcome(
                    placement.Id,
                    placement.EffectId,
                    placement.SceneId,
                    "invalid",
                    Error: $"Sound effect '{placement.EffectId}' for cue '{placement.Id}' "
                        + "is not in the manifest.");
            }

            return await GenerateAsync(
                    placement,
                    sceneRefs,
                    episodeId,
                    generateMissingEngine.Trim(),
                    planHash,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            LicencePolicy.EnsureAllowed(asset, profile);
        }
        catch (InvalidDataException exception)
        {
            return new SfxOutcome(
                placement.Id,
                placement.EffectId,
                placement.SceneId,
                "invalid",
                new SfxResultRecord
                {
                    PlacementId = placement.Id,
                    EffectId = placement.EffectId,
                    SceneId = placement.SceneId,
                    Status = "invalid",
                    PlanHash = planHash,
                    Source = asset.Source,
                    Licence = asset.Licence,
                    Attribution = asset.Attribution,
                    Error = exception.Message,
                },
                exception.Message);
        }

        if (!sceneRefs.TryGetValue(placement.SceneId, out var sceneRef))
        {
            return new SfxOutcome(
                placement.Id,
                placement.EffectId,
                placement.SceneId,
                "invalid",
                new SfxResultRecord
                {
                    PlacementId = placement.Id,
                    EffectId = placement.EffectId,
                    SceneId = placement.SceneId,
                    Status = "invalid",
                    PlanHash = planHash,
                    Source = asset.Source,
                    Licence = asset.Licence,
                    Attribution = asset.Attribution,
                    Error = $"Scene '{placement.SceneId}' has no graph node.",
                },
                $"Scene '{placement.SceneId}' has no graph node; run 'episode generate' first.");
        }

        var libraryPath = _manifestStore.ResolveLibraryPath(asset);
        if (!File.Exists(libraryPath))
        {
            return Failed(
                placement,
                asset,
                planHash,
                $"Sound effect '{asset.Id}' for cue '{placement.Id}' is missing its "
                + $"library file '{asset.Path}'.");
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(libraryPath, cancellationToken)
                .ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return Failed(
                    placement,
                    asset,
                    planHash,
                    $"Sound effect '{asset.Id}' for cue '{placement.Id}' is empty.");
            }

            var mediaType = MediaTypeFor(asset.Path);
            var storedAsset = await _assets
                .WriteAssetAsync(
                    _projectDirectory,
                    new GeneratedMediaAsset
                    {
                        ArtifactType = ArtifactTypes.Audio,
                        MediaType = mediaType,
                        FileName = Path.GetFileName(asset.Path),
                        Content = bytes,
                        DurationSeconds = asset.DurationSeconds,
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            await RecordAsync(placement, storedAsset.Asset.MediaId, hash, sceneRef, episodeId,
                    cancellationToken)
                .ConfigureAwait(false);
            var record = new SfxResultRecord
            {
                PlacementId = placement.Id,
                EffectId = placement.EffectId,
                SceneId = placement.SceneId,
                Status = "placed",
                PlanHash = planHash,
                Source = asset.Source,
                Licence = asset.Licence,
                Attribution = asset.Attribution,
                Engine = "library",
                DurationSeconds = asset.DurationSeconds,
                MediaId = storedAsset.Asset.MediaId,
                Path = storedAsset.Path,
                ContentHash = hash,
            };
            return new SfxOutcome(
                placement.Id, placement.EffectId, placement.SceneId, "placed", record);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Failed(placement, asset, planHash, exception.Message);
        }
    }

    private async Task<SfxOutcome> GenerateAsync(
        SfxPlacement placement,
        IReadOnlyDictionary<string, SfxSceneInput> sceneRefs,
        string? episodeId,
        string engine,
        string planHash,
        CancellationToken cancellationToken)
    {
        if (!sceneRefs.TryGetValue(placement.SceneId, out var sceneRef))
        {
            return new SfxOutcome(
                placement.Id,
                placement.EffectId,
                placement.SceneId,
                "invalid",
                Error: $"Scene '{placement.SceneId}' has no graph node.");
        }

        MediaRunOutcome run;
        try
        {
            run = await _media
                .RunAsync(
                    new MediaGenerationRequest
                    {
                        Modality = MediaModality.SoundEffect,
                        Prompt = $"Sound effect '{placement.EffectId}' for scene "
                            + $"'{placement.SceneId}'.",
                        Inputs = new[]
                        {
                            new MediaGenerationInput
                            {
                                ArtifactId = sceneRef.Ref.ArtifactId,
                                Version = sceneRef.Ref.Version,
                                ArtifactType = ArtifactTypes.Scene,
                                ContentHash = sceneRef.ContentHash,
                            },
                        },
                        Engine = engine,
                        DurationSeconds = placement.DurationSeconds
                            ?? DefaultGeneratedDurationSeconds,
                        Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["cue_id"] = placement.Id,
                            ["effect_id"] = placement.EffectId,
                            ["scene_id"] = placement.SceneId,
                            ["duration_seconds"] = (placement.DurationSeconds
                                    ?? DefaultGeneratedDurationSeconds)
                                .ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                        },
                    },
                    episodeId,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new SfxOutcome(
                placement.Id, placement.EffectId, placement.SceneId, "failed",
                Error: exception.Message);
        }

        if (run.Status != MediaResultStatus.Succeeded
            || run.Error is not null
            || run.Result.Assets.Count == 0)
        {
            return new SfxOutcome(
                placement.Id,
                placement.EffectId,
                placement.SceneId,
                "failed",
                Error: run.Error ?? run.Result.Error?.Message
                    ?? $"Sound effect '{placement.EffectId}' failed to generate.");
        }

        var generated = run.Result.Assets[0];
        var record = new SfxResultRecord
        {
            PlacementId = placement.Id,
            EffectId = placement.EffectId,
            SceneId = placement.SceneId,
            Status = "placed",
            PlanHash = planHash,
            Engine = run.Result.Provenance.EngineId,
            Licence = run.Result.Provenance.Licence,
            Attribution = run.Result.Provenance.Attribution,
            DurationSeconds = generated.DurationSeconds,
            MediaId = generated.MediaId,
            Path = MediaArtifactStore.PathFor(
                _projectDirectory,
                generated.MediaId,
                MediaArtifactStore.AssetBaseName
                + MediaArtifactStore.ExtensionFor(generated.MediaType)),
            ContentHash = generated.ContentHash,
        };
        return new SfxOutcome(
            placement.Id, placement.EffectId, placement.SceneId, "placed", record);
    }

    private static SfxOutcome Failed(
        SfxPlacement placement,
        SoundEffectAsset asset,
        string planHash,
        string error) =>
        new(
            placement.Id,
            placement.EffectId,
            placement.SceneId,
            "failed",
            new SfxResultRecord
            {
                PlacementId = placement.Id,
                EffectId = placement.EffectId,
                SceneId = placement.SceneId,
                Status = "failed",
                PlanHash = planHash,
                Source = asset.Source,
                Licence = asset.Licence,
                Attribution = asset.Attribution,
                Error = error,
            },
            error);

    private async Task RecordAsync(
        SfxPlacement placement,
        string mediaId,
        string contentHash,
        SfxSceneInput sceneRef,
        string? episodeId,
        CancellationToken cancellationToken)
    {
        var repository = new ArtifactGraphRepository(new ProjectDatabase(_projectDirectory));
        var family = DraftArtifactFamily.For(episodeId, ArtifactTypes.Audio);
        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var existing = graph.Versions(family).LastOrDefault(node =>
                string.Equals(node.RecordId, placement.Id, StringComparison.Ordinal)
                && string.Equals(node.ContentHash, contentHash, StringComparison.Ordinal));
            if (existing is null)
            {
                var head = graph.Head(family);
                var reference = new ArtifactRef(family, (head?.Ref.Version ?? 0) + 1);
                graph.AddNode(ArtifactNode.Create(
                    _projectId,
                    reference,
                    ArtifactTypes.Audio,
                    ArtifactStatus.Draft,
                    _clock.GetUtcNow(),
                    episodeId,
                    placement.Id,
                    contentHash));
                if (head is not null)
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        _projectId, reference, head.Ref, ArtifactEdgeRole.Primary));
                }

                graph.AddEdge(ArtifactEdge.Create(
                    _projectId, reference, sceneRef.Ref, ArtifactEdgeRole.Primary));
            }
            else
            {
                graph.AddEdge(ArtifactEdge.Create(
                    _projectId, existing.Ref, sceneRef.Ref, ArtifactEdgeRole.Primary));
            }

            try
            {
                await repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; rebuild against its new head.
            }
        }
    }

    private Task WriteCreditsAsync(
        IEnumerable<SfxResultRecord> results,
        CancellationToken cancellationToken) =>
        SfxPlacementStore.WriteAtomicallyAsync(
            Path.Combine(_store.DirectoryPath, "credits.md"),
            SfxCredits.Render(results),
            cancellationToken);

    private static string MediaTypeFor(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".wav" => "audio/wav",
            ".mp3" => "audio/mpeg",
            ".flac" => "audio/flac",
            ".ogg" => "audio/ogg",
            _ => throw new InvalidDataException(
                $"Sound effect '{path}' has an unsupported extension; use WAV, MP3, FLAC or OGG."),
        };
}
