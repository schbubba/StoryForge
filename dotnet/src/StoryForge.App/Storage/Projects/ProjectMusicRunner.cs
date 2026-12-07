using System.Globalization;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Music;

namespace StoryForge.App.Storage.Projects;

/// <summary>A scene's graph version and exact content hash, for cue lineage.</summary>
public sealed record MusicSceneInput(string SceneId, ArtifactRef Ref, string ContentHash);

/// <summary>The durable outcome of one music cue.</summary>
public sealed record MusicCueOutcome(
    string CueId,
    string Status,
    MusicCueRecord? Record = null,
    string? Error = null);

/// <summary>Every requested cue's outcome, including failures.</summary>
public sealed record MusicRunResult(IReadOnlyList<MusicCueOutcome> Cues)
{
    public int FailedCount => Cues.Count(cue => cue.Status == "failed");

    /// <summary>Cues rejected as invalid data, such as an unrecorded scene.</summary>
    public int InvalidCount => Cues.Count(cue => cue.Status == "invalid");

    /// <summary>3 for invalid data, 4 for a service failure, otherwise 0.</summary>
    public int ExitCode => InvalidCount > 0 ? 3 : FailedCount > 0 ? 4 : 0;
}

/// <summary>
/// Renders music cues through the media contract. Mood, looping, trimming and
/// loudness stay in Python; this class only requests one cue at a time, stores
/// the returned audio and records the scene lineage.
/// </summary>
public sealed class ProjectMusicRunner
{
    private readonly ProjectMediaRunner _media;
    private readonly MusicCueStore _store;
    private readonly string _projectDirectory;

    public ProjectMusicRunner(
        ProjectMediaRunner media,
        string projectDirectory,
        string scopeId)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);

        _media = media;
        _store = new MusicCueStore(projectDirectory, scopeId);
        _projectDirectory = projectDirectory;
    }

    /// <summary>Renders one cue or every cue in the sheet.</summary>
    /// <exception cref="InvalidDataException">
    /// No selection was made or the selected cue is absent.
    /// </exception>
    public async Task<MusicRunResult> RunAsync(
        CueSheet sheet,
        IReadOnlyDictionary<string, MusicSceneInput> sceneRefs,
        string? episodeId,
        string? cueId,
        bool allCues,
        string? engine,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(sceneRefs);

        if (!allCues && string.IsNullOrWhiteSpace(cueId))
        {
            throw new InvalidDataException(
                "Select one cue or all cues before rendering music.");
        }

        var selected = sheet.Cues;
        if (!string.IsNullOrWhiteSpace(cueId))
        {
            selected = sheet.Cues
                .Where(cue => string.Equals(cue.Id, cueId.Trim(), StringComparison.Ordinal))
                .ToArray();
            if (selected.Count == 0)
            {
                throw new InvalidDataException(
                    $"Cue '{cueId}' is not part of the stored cue sheet.");
            }
        }

        var stored = await _store.LoadResultsAsync(sheet.Hash(), cancellationToken)
            .ConfigureAwait(false);
        var existing = stored.Stale
            ? new Dictionary<string, MusicCueRecord>(StringComparer.Ordinal)
            : stored.Cues.ToDictionary(cue => cue.CueId, StringComparer.Ordinal);
        var outcomes = new List<MusicCueOutcome>(selected.Count);

        foreach (var cue in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sceneRefs.TryGetValue(cue.SceneId, out var sceneRef))
            {
                outcomes.Add(new MusicCueOutcome(
                    cue.Id,
                    "invalid",
                    Error: $"Scene '{cue.SceneId}' has no graph node; run 'episode generate' first."));
                continue;
            }

            MediaRunOutcome run;
            try
            {
                run = await _media
                    .RunAsync(
                        Request(cue, sceneRef, engine),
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
                outcomes.Add(new MusicCueOutcome(cue.Id, "failed", Error: exception.Message));
                continue;
            }

            var failed = run.Status != MediaResultStatus.Succeeded
                || run.Error is not null
                || run.Result.Assets.Count == 0;
            if (failed)
            {
                var error = run.Error
                    ?? run.Result.Error?.Message
                    ?? "Music generation failed.";
                var record = new MusicCueRecord
                {
                    CueId = cue.Id,
                    SceneId = cue.SceneId,
                    Status = "failed",
                    SheetHash = sheet.Hash(),
                    Engine = run.Result.Provenance.EngineId,
                    ModelId = run.Result.Provenance.ModelId,
                    Licence = run.Result.Provenance.Licence,
                    Seed = RequestSeed(cue),
                    Error = error,
                };
                existing[cue.Id] = record;
                outcomes.Add(new MusicCueOutcome(cue.Id, "failed", record, error));
                continue;
            }

            var asset = run.Result.Assets[0];
            var succeeded = new MusicCueRecord
            {
                CueId = cue.Id,
                SceneId = cue.SceneId,
                Status = "rendered",
                SheetHash = sheet.Hash(),
                Engine = run.Result.Provenance.EngineId,
                ModelId = run.Result.Provenance.ModelId,
                Licence = run.Result.Provenance.Licence,
                Seed = RequestSeed(cue),
                DurationSeconds = cue.DurationSeconds,
                MediaId = asset.MediaId,
                Path = MediaArtifactStore.PathFor(
                    _projectDirectory,
                    asset.MediaId,
                    MediaArtifactStore.AssetBaseName
                    + MediaArtifactStore.ExtensionFor(asset.MediaType)),
            };
            existing[cue.Id] = succeeded;
            outcomes.Add(new MusicCueOutcome(cue.Id, "rendered", succeeded));
        }

        try
        {
            await _store.SaveResultsAsync(sheet.Hash(), existing.Values, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            for (var index = 0; index < outcomes.Count; index++)
            {
                if (outcomes[index].Status == "rendered")
                {
                    outcomes[index] = new MusicCueOutcome(
                        outcomes[index].CueId,
                        "failed",
                        outcomes[index].Record,
                        $"Music result storage failed: {exception.Message}");
                }
            }
        }

        return new MusicRunResult(outcomes);
    }

    private static int RequestSeed(MusicCue cue) => (int)(cue.Seed % int.MaxValue);

    private static MediaGenerationRequest Request(
        MusicCue cue,
        MusicSceneInput sceneRef,
        string? engine) =>
        new()
        {
            Modality = MediaModality.Music,
            Prompt = $"Instrumental score for scene '{cue.SceneId}'. Mood: {cue.Mood}.",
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
            Engine = string.IsNullOrWhiteSpace(engine) ? "fake-music" : engine.Trim(),
            Seed = RequestSeed(cue),
            DurationSeconds = cue.DurationSeconds,
            Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["cue_id"] = cue.Id,
                ["scene_id"] = cue.SceneId,
                ["mood"] = cue.Mood,
                ["start_seconds"] = cue.StartSeconds.ToString(
                    "0.###", CultureInfo.InvariantCulture),
                ["target_level_dbfs"] = cue.TargetLevelDbfs.ToString(
                    "0.###", CultureInfo.InvariantCulture),
                ["ducking_db"] = cue.DuckingDb.ToString(
                    "0.###", CultureInfo.InvariantCulture),
            },
        };
}
