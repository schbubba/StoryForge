using System.Globalization;
using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Music;
using StoryForge.ShortDrama.Sfx;
using StoryForge.ShortDrama.Shots;
using StoryForge.ShortDrama.Timeline;
using StoryForge.ShortDrama.Voice;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Builds the deterministic timeline from already rendered artifacts and asks
/// the Python renderer for the MP4. All media processing stays in Python.
/// </summary>
public sealed class AssemblyCommand
{
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly IEpisodeRenderer _renderer;
    private readonly TimeProvider _clock;

    public AssemblyCommand(
        ProjectWorkspaceResolver workspaces,
        IEpisodeRenderer renderer,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(clock);

        _workspaces = workspaces;
        _renderer = renderer;
        _clock = clock;
    }

    /// <summary>Builds the timeline and renders one episode.</summary>
    public async Task<int> RenderAsync(
        string projectId,
        string? episodeId,
        string outlineId,
        string outputPath,
        int? fps,
        double? loudness,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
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

        var projectDirectory = workspace.Project.Directory;
        var scope = Path.GetFileName(outline.Directory);
        var shots = await new ShotPlanStore()
            .LoadAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        var episodeScope = outline.Scope.EpisodeId;
        var stills = await LoadStillsAsync(projectDirectory, episodeScope, cancellationToken)
            .ConfigureAwait(false);

        var voice = await new VoiceManifestStore(projectDirectory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var storedScenes = await store.LoadScenesAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        var dialogue = Dialogue(storedPlan.Plan, storedScenes, voice, episodeScope);

        var musicStore = new MusicCueStore(projectDirectory, scope);
        var music = new List<MusicClip>();
        if (File.Exists(musicStore.SheetPath))
        {
            var sheet = await musicStore.LoadSheetAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(
                sheet.Sheet.ScenePlanHash,
                ShotPlanBuilder.ScenePlanHash(storedPlan.Plan),
                StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The stored cue sheet was built from another scene plan; run 'music plan' again.");
            }

            var results = await musicStore
                .LoadResultsAsync(sheet.Hash, cancellationToken)
                .ConfigureAwait(false);
            var rendered = results.Stale
                ? new Dictionary<string, MusicCueRecord>(StringComparer.Ordinal)
                : results.Cues.ToDictionary(cue => cue.CueId, StringComparer.Ordinal);
            foreach (var cue in sheet.Sheet.Cues)
            {
                if (!rendered.TryGetValue(cue.Id, out var record)
                    || record.Status != "rendered"
                    || record.Path is null)
                {
                    throw new InvalidDataException(
                        $"Music cue '{cue.Id}' has no rendered audio; run 'music render' first.");
                }

                music.Add(new MusicClip(
                    cue.Id,
                    cue.SceneId,
                    record.MediaId ?? cue.Id,
                    MediaArtifactStore.StoredRelativePath(projectDirectory, record.Path),
                    cue.StartSeconds,
                    record.DurationSeconds ?? cue.DurationSeconds,
                    cue.DuckingDb));
            }
        }

        var sfxStore = new SfxPlacementStore(projectDirectory, scope);
        var effects = new List<EffectClip>();
        if (File.Exists(sfxStore.PlanPath))
        {
            var plan = await sfxStore.LoadPlanAsync(cancellationToken).ConfigureAwait(false);
            var results = await sfxStore
                .LoadResultsAsync(plan.Hash, cancellationToken)
                .ConfigureAwait(false);
            var placed = results.Stale
                ? new Dictionary<string, SfxResultRecord>(StringComparer.Ordinal)
                : results.Results.ToDictionary(item => item.PlacementId, StringComparer.Ordinal);
            foreach (var placement in plan.Plan.Placements)
            {
                if (!placed.TryGetValue(placement.Id, out var record)
                    || record.Status != "placed"
                    || record.Path is null)
                {
                    throw new InvalidDataException(
                        $"Sound effect '{placement.Id}' has no stored audio; run 'sfx render' first.");
                }

                var planned = placement.DurationSeconds;
                var duration = record.DurationSeconds
                    ?? planned
                    ?? throw new InvalidDataException(
                        $"Sound effect '{placement.Id}' has no duration.");
                // A rendered file can be longer than the planned placement.
                // Never let that extra tail pass the episode's timeline check.
                if (planned is double limit)
                {
                    duration = Math.Min(duration, limit);
                }
                effects.Add(new EffectClip(
                    placement.Id,
                    placement.SceneId,
                    placement.EffectId,
                    record.MediaId ?? placement.Id,
                    MediaArtifactStore.StoredRelativePath(projectDirectory, record.Path),
                    placement.TimeSeconds,
                    duration,
                    placement.GainDb,
                    placement.Pan));
            }
        }

        var artifacts = new ArtifactGraphRepository(
            new ProjectDatabase(projectDirectory));
        var scenePlanRef = await FindScenePlanRefAsync(
                artifacts, episodeScope, scope, cancellationToken)
            .ConfigureAwait(false);

        var timeline = TimelineBuilder.Create(
            storedPlan.Plan,
            shots.Plan,
            stills,
            dialogue,
            music,
            effects,
            File.Exists(musicStore.SheetPath)
                ? (await musicStore.LoadSheetAsync(cancellationToken).ConfigureAwait(false)).Sheet
                : null,
            File.Exists(sfxStore.PlanPath)
                ? (await sfxStore.LoadPlanAsync(cancellationToken).ConfigureAwait(false)).Plan
                : null,
            new TimelineOptions
            {
                Fps = fps ?? 30,
                LoudnessLufs = loudness ?? -16.0,
            });

        var fullOutput = Path.GetFullPath(outputPath);
        if (!string.Equals(
            Path.GetExtension(fullOutput), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The episode output must be an .mp4 file.");
        }

        var runner = new EpisodeAssemblyRunner(
            _renderer, projectDirectory, _clock);
        var result = await runner
            .RunAsync(
                timeline,
                scope,
                workspace.Project.Project.Id,
                episodeScope,
                fullOutput,
                scenePlanRef,
                artifacts,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"timeline={result.Stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"timelineHash={result.Stored.Hash}").ConfigureAwait(false);
        await output.WriteLineAsync($"output={result.Receipt.OutputPath}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"duration={result.Receipt.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"frames={result.Receipt.Frames}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"streams=video:{result.Receipt.VideoStreams},audio:{result.Receipt.AudioStreams},subtitles:{result.Receipt.SubtitleStreams}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"timelineClips=video:{timeline.Video.Count},dialogue:{timeline.Dialogue.Count},music:{timeline.Music.Count},effects:{timeline.Effects.Count},subtitles:{timeline.Subtitles.Count}")
            .ConfigureAwait(false);
        return result.Receipt.VideoStreams == 1 && result.Receipt.AudioStreams == 1 ? 0 : 4;
    }

    private static List<TimelineDialogue> Dialogue(
        EpisodeScenePlan plan,
        IReadOnlyList<StoredSceneArtifact> scenes,
        VoiceManifest manifest,
        string? episodeId)
    {
        var rendered = manifest.Lines
            .Where(line => string.Equals(
                line.EpisodeId, episodeId ?? string.Empty, StringComparison.Ordinal))
            .ToDictionary(line => line.LineId, StringComparer.Ordinal);
        var textByScene = scenes.ToDictionary(
            scene => scene.SceneId, scene => scene.Text, StringComparer.Ordinal);
        var dialogue = new List<TimelineDialogue>();
        foreach (var scene in plan.Scenes)
        {
            if (!textByScene.TryGetValue(scene.Id, out var text))
            {
                throw new InvalidDataException(
                    $"Scene '{scene.Id}' has no generated text; run 'episode generate' first.");
            }

            var script = DialogueScriptParser.Extract(scene.Id, text, scene.CharacterIds);
            if (script.Errors.Count > 0)
            {
                throw new InvalidDataException(script.Errors[0].Message);
            }

            foreach (var line in script.Lines)
            {
                if (!rendered.TryGetValue(line.Id, out var record))
                {
                    throw new InvalidDataException(
                        $"Dialogue line '{line.Id}' has no rendered voice; run 'voice render' first.");
                }

                if (record.DurationSeconds is not double duration || duration <= 0)
                {
                    throw new InvalidDataException(
                        $"Dialogue line '{line.Id}' has no rendered duration.");
                }

                if (string.IsNullOrWhiteSpace(record.Path))
                {
                    throw new InvalidDataException(
                        $"Dialogue line '{line.Id}' has no stored audio path.");
                }

                dialogue.Add(new TimelineDialogue(
                    line.Id,
                    line.SceneId,
                    line.CharacterId,
                    line.Text,
                    record.MediaId,
                    record.Path,
                    line.Ordinal,
                    duration));
            }
        }

        return dialogue;
    }

    private static async Task<List<TimelineStill>> LoadStillsAsync(
        string projectDirectory,
        string? episodeId,
        CancellationToken cancellationToken)
    {
        var directory = Path.Combine(
            projectDirectory, MediaArtifactStore.DirectoryName,
            MediaArtifactStore.ResultsDirectoryName);
        if (!Directory.Exists(directory))
        {
            return new List<TimelineStill>();
        }

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var byShot = new Dictionary<string, (DateTimeOffset Created, TimelineStill Still)>(
            StringComparer.Ordinal);
        foreach (var path in Directory
            .EnumerateFiles(directory, "*.json")
            .OrderBy(candidate => candidate, StringComparer.Ordinal))
        {
            MediaResultRecord? record;
            try
            {
                record = JsonSerializer.Deserialize<MediaResultRecord>(
                    await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false),
                    options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (record is null
                || record.Status != MediaResultStatus.Succeeded
                || record.Modality != "image"
                || record.Assets.Count == 0
                || !record.Provenance.Parameters.TryGetValue("shot_id", out var shotId)
                || string.IsNullOrWhiteSpace(shotId))
            {
                continue;
            }

            if (episodeId is not null
                && !record.Provenance.Inputs.Any(input =>
                    string.Equals(input.ArtifactType, ArtifactTypes.Shot, StringComparison.Ordinal)
                    && input.ArtifactId.StartsWith(
                        episodeId + ":", StringComparison.Ordinal)))
            {
                continue;
            }

            var asset = record.Assets[0];
            var still = new TimelineStill(
                shotId,
                asset.MediaId,
                Relative(
                    projectDirectory,
                    MediaArtifactStore.PathFor(
                        projectDirectory,
                        asset.MediaId,
                        MediaArtifactStore.AssetBaseName
                        + MediaArtifactStore.ExtensionFor(asset.MediaType))));
            // Equal timestamps are resolved by media id so the chosen still is a
            // pure function of the stored results, not filesystem order.
            if (!byShot.TryGetValue(shotId, out var existing)
                || record.CreatedAt > existing.Created
                || (record.CreatedAt == existing.Created
                    && string.CompareOrdinal(still.AssetId, existing.Still.AssetId) > 0))
            {
                byShot[shotId] = (record.CreatedAt, still);
            }
        }

        return byShot.Values.Select(item => item.Still).ToList();
    }

    private static async Task<ArtifactRef?> FindScenePlanRefAsync(
        ArtifactGraphRepository artifacts,
        string? episodeId,
        string scope,
        CancellationToken cancellationToken)
    {
        var snapshot = await artifacts
            .LoadSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var family = DraftArtifactFamily.For(episodeId, ArtifactTypes.ScenePlan);
        return snapshot.Graph.Versions(family)
            .LastOrDefault(node => string.Equals(
                node.RecordId, scope, StringComparison.Ordinal))
            ?.Ref;
    }

    private static string Relative(string projectDirectory, string path) =>
        Path.GetRelativePath(projectDirectory, path).Replace('\\', '/');
}
