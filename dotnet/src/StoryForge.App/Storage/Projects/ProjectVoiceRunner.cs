using System.Globalization;
using System.Security.Cryptography;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Voice;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>One scene's text, present characters and the graph version to link.</summary>
public sealed record VoiceSceneSource(
    string SceneId,
    int Number,
    string Text,
    IReadOnlyCollection<string> Characters,
    ArtifactRef GraphRef);

/// <summary>The durable outcome of one dialogue line.</summary>
public sealed record VoiceLineOutcome(
    string LineId,
    string Status,
    VoiceLineRecord? Record = null,
    string? Error = null,
    bool InvalidData = false);

/// <summary>Every requested line's outcome, including failures.</summary>
public sealed record VoiceRunResult(IReadOnlyList<VoiceLineOutcome> Lines, int CacheHits)
{
    public int FailedCount => Lines.Count(line => line.Status == "failed");

    /// <summary>Whether any failure is invalid input rather than a service fault.</summary>
    public bool HasInvalidData => Lines.Any(line => line.InvalidData);
}

/// <summary>
/// Renders dialogue line by line through the media contract. Voice choice,
/// synthesis, pitch and loudness normalization all happen in the Python
/// service; this class only applies the lexicon, resolves casting, reuses a
/// verified cached file and records lineage.
/// </summary>
public sealed class ProjectVoiceRunner
{
    private readonly ProjectMediaRunner _media;
    private readonly IArtifactGraphStore _artifacts;
    private readonly string _projectDirectory;

    public ProjectVoiceRunner(
        ProjectMediaRunner media,
        IArtifactGraphStore artifacts,
        string projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);

        _media = media;
        _artifacts = artifacts;
        _projectDirectory = projectDirectory;
    }

    /// <summary>Renders one line or every line in the supplied scenes.</summary>
    /// <exception cref="InvalidDataException">
    /// No selection was made or the selected line is absent.
    /// </exception>
    public async Task<VoiceRunResult> RunAsync(
        VoiceCastingMap casting,
        PronunciationLexicon lexicon,
        IReadOnlyList<VoiceSceneSource> scenes,
        string? episodeId,
        string? lineId,
        bool allLines,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(casting);
        ArgumentNullException.ThrowIfNull(lexicon);
        ArgumentNullException.ThrowIfNull(scenes);

        if (!allLines && string.IsNullOrWhiteSpace(lineId))
        {
            throw new InvalidDataException(
                "Select one line or all lines before rendering dialogue.");
        }

        var lines = new List<(VoiceSceneSource Scene, DialogueLine Line)>();
        var parseErrors = new List<(VoiceSceneSource Scene, DialogueParseError Error)>();
        foreach (var scene in scenes)
        {
            var script = DialogueScriptParser.Extract(
                scene.SceneId, scene.Text, scene.Characters);
            lines.AddRange(script.Lines.Select(line => (scene, line)));
            parseErrors.AddRange(script.Errors.Select(error => (scene, error)));
        }

        var selectedError = Array.Empty<(VoiceSceneSource Scene, DialogueParseError Error)>();
        if (!string.IsNullOrWhiteSpace(lineId))
        {
            var wanted = lineId.Trim();
            lines = lines
                .Where(item => string.Equals(item.Line.Id, wanted, StringComparison.Ordinal))
                .ToList();
            selectedError = parseErrors
                .Where(item => string.Equals(
                    item.Error.LineId, wanted, StringComparison.Ordinal))
                .ToArray();
            if (lines.Count == 0 && selectedError.Length == 0)
            {
                throw new InvalidDataException(
                    $"Dialogue line '{wanted}' is not present in the supplied scenes.");
            }
        }
        else
        {
            selectedError = parseErrors.ToArray();
        }

        var manifestStore = new VoiceManifestStore(_projectDirectory);
        var manifest = await manifestStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var assets = manifest.Assets.ToDictionary(
            asset => asset.CacheKey, StringComparer.Ordinal);
        var lineRecords = manifest.Lines.ToDictionary(
            record => VoiceManifestStore.LineKey(record.EpisodeId, record.LineId),
            StringComparer.Ordinal);
        var episode = episodeId ?? string.Empty;
        var outcomes = new List<VoiceLineOutcome>(lines.Count + selectedError.Length);
        var cacheHits = 0;

        foreach (var (_, error) in selectedError)
        {
            outcomes.Add(new VoiceLineOutcome(
                error.LineId, "failed", Error: error.Message, InvalidData: true));
        }

        foreach (var (scene, line) in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = casting.For(line.CharacterId);
            if (entry is null)
            {
                outcomes.Add(new VoiceLineOutcome(
                    line.Id,
                    "failed",
                    Error: $"Character '{line.CharacterId}' is not cast for line '{line.Id}'.",
                    InvalidData: true));
                continue;
            }

            var spoken = lexicon.Apply(line.Text);
            var cacheKey = CacheKey(entry, spoken, lexicon.Hash());
            if (assets.TryGetValue(cacheKey, out var cached)
                && CachedFileMatches(cached))
            {
                cacheHits++;
                var reused = Record(episode, line, spoken, cacheKey, cached);
                try
                {
                    await RecordReuseAsync(cached, scene, cancellationToken)
                        .ConfigureAwait(false);
                    await PersistAsync(
                            manifestStore, assets, lineRecords, reused, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    outcomes.Add(new VoiceLineOutcome(
                        line.Id,
                        "failed",
                        Error: $"Cached audio could not be recorded: {exception.Message}"));
                    continue;
                }

                outcomes.Add(new VoiceLineOutcome(line.Id, "cached", reused));
                continue;
            }

            MediaRunOutcome run;
            try
            {
                run = await _media
                    .RunAsync(
                        Request(scene, line, entry, spoken, cacheKey, lexicon.Hash()),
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
                outcomes.Add(new VoiceLineOutcome(line.Id, "failed", Error: exception.Message));
                continue;
            }

            if (run.Status != MediaResultStatus.Succeeded
                || run.Error is not null
                || run.Result.Assets.Count == 0)
            {
                outcomes.Add(new VoiceLineOutcome(
                    line.Id,
                    "failed",
                    Error: run.Error ?? run.Result.Error?.Message ?? "Speech generation failed."));
                continue;
            }

            var asset = run.Result.Assets[0];
            var relativePath = $"media/{asset.MediaId}/{asset.FileName}";
            string contentHash;
            long byteLength;
            try
            {
                (contentHash, byteLength) = HashFile(relativePath);
            }
            catch (Exception exception)
            {
                outcomes.Add(new VoiceLineOutcome(
                    line.Id,
                    "failed",
                    Error: $"Rendered audio could not be read back: {exception.Message}"));
                continue;
            }

            var assetRecord = new VoiceAssetRecord
            {
                CacheKey = cacheKey,
                Engine = run.Result.Provenance.EngineId,
                VoiceId = entry.VoiceId,
                Rate = entry.Rate,
                Pitch = entry.Pitch,
                LoudnessDbfs = entry.LoudnessDbfs,
                MediaId = asset.MediaId,
                Path = relativePath,
                ContentHash = contentHash,
                ByteLength = byteLength,
                DurationSeconds = asset.DurationSeconds,
            };
            var record = Record(episode, line, spoken, cacheKey, assetRecord);

            try
            {
                assets[cacheKey] = assetRecord;
                await PersistAsync(
                        manifestStore, assets, lineRecords, record, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                outcomes.Add(new VoiceLineOutcome(
                    line.Id,
                    "failed",
                    Error: $"Audio was stored but the voice manifest failed: {exception.Message}"));
                continue;
            }

            outcomes.Add(new VoiceLineOutcome(line.Id, "rendered", record));
        }

        return new VoiceRunResult(outcomes, cacheHits);
    }

    private static async Task PersistAsync(
        VoiceManifestStore store,
        Dictionary<string, VoiceAssetRecord> assets,
        Dictionary<string, VoiceLineRecord> lines,
        VoiceLineRecord record,
        CancellationToken cancellationToken)
    {
        lines[VoiceManifestStore.LineKey(record.EpisodeId, record.LineId)] = record;
        await store
            .SaveAsync(assets.Values, lines.Values, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Links a reused audio asset to the scene that reuses it, so lineage is not
    /// lost when cached bytes skip synthesis.
    /// </summary>
    private async Task RecordReuseAsync(
        VoiceAssetRecord cached,
        VoiceSceneSource scene,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await _artifacts
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var audio = graph.Nodes.LastOrDefault(node =>
                string.Equals(node.ArtifactType, ArtifactTypes.Audio, StringComparison.Ordinal)
                && string.Equals(node.RecordId, cached.MediaId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Cached audio '{cached.MediaId}' has no graph node to link.");
            if (!graph.TryGetNode(scene.GraphRef, out _))
            {
                throw new InvalidDataException(
                    $"Scene '{scene.SceneId}' has no graph node to link reused audio.");
            }

            var linked = graph.Inputs(audio.Ref).Any(edge =>
                edge.Parent.Equals(scene.GraphRef));
            if (linked)
            {
                return;
            }

            graph.AddEdge(ArtifactEdge.Create(
                graph.ProjectId, audio.Ref, scene.GraphRef, ArtifactEdgeRole.Primary));
            try
            {
                await _artifacts
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (ArtifactGraphConflictException) when (attempt < 3)
            {
                // Another writer changed the graph; reload and try again.
            }
        }
    }

    private static VoiceLineRecord Record(
        string episodeId,
        DialogueLine line,
        string spoken,
        string cacheKey,
        VoiceAssetRecord asset) =>
        new()
        {
            EpisodeId = episodeId,
            LineId = line.Id,
            SceneId = line.SceneId,
            CharacterId = line.CharacterId,
            Text = spoken,
            Engine = asset.Engine,
            VoiceId = asset.VoiceId,
            Rate = asset.Rate,
            Pitch = asset.Pitch,
            LoudnessDbfs = asset.LoudnessDbfs,
            CacheKey = cacheKey,
            MediaId = asset.MediaId,
            Path = asset.Path,
            ContentHash = asset.ContentHash,
            ByteLength = asset.ByteLength,
            DurationSeconds = asset.DurationSeconds,
        };

    private bool CachedFileMatches(VoiceAssetRecord cached)
    {
        try
        {
            var (hash, length) = HashFile(cached.Path);
            return length == cached.ByteLength
                && string.Equals(hash, cached.ContentHash, StringComparison.Ordinal);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private (string Hash, long Length) HashFile(string relativePath)
    {
        var root = System.IO.Path.GetFullPath(_projectDirectory);
        var path = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(root, relativePath));
        if (!path.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Voice audio path '{relativePath}' leaves the project directory.");
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"Voice audio '{relativePath}' is missing.", path);
        }

        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return (hash, info.Length);
    }

    private static string CacheKey(
        VoiceCastEntry entry,
        string text,
        string lexiconHash) =>
        ArtifactContentHash.OfText(string.Create(
            CultureInfo.InvariantCulture,
            $"{entry.Engine}\t{entry.VoiceId}\t{entry.Rate:0.###}\t{entry.Pitch:0.###}\t"
            + $"{entry.LoudnessDbfs:0.###}\t{lexiconHash}\t{text}"));

    private static MediaGenerationRequest Request(
        VoiceSceneSource scene,
        DialogueLine line,
        VoiceCastEntry entry,
        string spoken,
        string cacheKey,
        string lexiconHash) =>
        new()
        {
            Modality = MediaModality.Speech,
            Prompt = $"Speak dialogue for {line.CharacterId}.",
            Text = spoken,
            Inputs = new[]
            {
                new MediaGenerationInput
                {
                    ArtifactId = scene.GraphRef.ArtifactId,
                    Version = scene.GraphRef.Version,
                    ArtifactType = ArtifactTypes.Scene,
                    ContentHash = ArtifactContentHash.OfText(scene.Text),
                },
            },
            Engine = entry.Engine,
            VoiceId = entry.VoiceId,
            Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["character_id"] = line.CharacterId,
                ["line_id"] = line.Id,
                ["scene_id"] = line.SceneId,
                ["speed"] = entry.Rate.ToString("0.###", CultureInfo.InvariantCulture),
                ["pitch"] = entry.Pitch.ToString("0.###", CultureInfo.InvariantCulture),
                ["loudness_dbfs"] = entry.LoudnessDbfs.ToString(
                    "0.###", CultureInfo.InvariantCulture),
                ["cache_key"] = cacheKey,
                ["lexicon_hash"] = lexiconHash,
            },
        };
}
