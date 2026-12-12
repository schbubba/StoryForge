using System.Globalization;
using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Voice;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Manages a project's voice cast and pronunciation lexicon, and renders
/// dialogue line by line through the inference service. Audio is stored and
/// linked here; synthesis, pitch and loudness stay in Python.
/// </summary>
public sealed class VoiceCommand
{
    private readonly IInferenceServiceClient _client;
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly TimeProvider _clock;

    public VoiceCommand(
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

    /// <summary>Adds or replaces one character's voice.</summary>
    public async Task<int> CastSetAsync(
        string projectId,
        VoiceCastEntry entry,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var store = new VoiceCastingStore(workspace.Project.Directory);
        var existing = store.Exists()
            ? (await store.LoadAsync(cancellationToken).ConfigureAwait(false)).Casting
            : VoiceCastingMap.Create(Array.Empty<VoiceCastEntry>());
        var updated = VoiceCastingMap.Create(
            existing.Voices
                .Where(item => !string.Equals(
                    item.CharacterId, entry.CharacterId, StringComparison.Ordinal))
                .Append(entry));
        var stored = await store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"cast={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"voices={updated.Voices.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints every cast voice.</summary>
    public async Task<int> CastShowAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var stored = await new VoiceCastingStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"cast={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        foreach (var voice in stored.Casting.Voices)
        {
            await output.WriteLineAsync(
                    $"character={voice.CharacterId} engine={voice.Engine} "
                    + $"voice={voice.VoiceId} rate={Number(voice.Rate)} "
                    + $"pitch={Number(voice.Pitch)} loudness={Number(voice.LoudnessDbfs)}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Adds or replaces one pronunciation.</summary>
    public async Task<int> LexiconSetAsync(
        string projectId,
        string term,
        string replacement,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(term);
        ArgumentException.ThrowIfNullOrWhiteSpace(replacement);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var store = new PronunciationLexiconStore(workspace.Project.Directory);
        var existing = store.Exists()
            ? (await store.LoadAsync(cancellationToken).ConfigureAwait(false)).Lexicon
            : PronunciationLexicon.Create(Array.Empty<LexiconEntry>());
        var updated = PronunciationLexicon.Create(
            existing.Entries
                .Where(item => !string.Equals(
                    item.Term, term.Trim(), StringComparison.OrdinalIgnoreCase))
                .Append(new LexiconEntry { Term = term, Replacement = replacement }));
        var stored = await store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"lexicon={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"entries={updated.Entries.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints every pronunciation.</summary>
    public async Task<int> LexiconShowAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var stored = await new PronunciationLexiconStore(workspace.Project.Directory)
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"lexicon={stored.Path}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash={stored.Hash}").ConfigureAwait(false);
        foreach (var entry in stored.Lexicon.Entries)
        {
            await output.WriteLineAsync(
                    $"term={entry.Term} replacement={entry.Replacement}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Renders one dialogue line or every line in an episode's scenes.</summary>
    public async Task<int> RenderAsync(
        string projectId,
        string? episodeId,
        string outlineId,
        string? lineId,
        bool allLines,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outlineId);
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

        var storedScenes = await store.LoadScenesAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        var byId = storedScenes.ToDictionary(
            scene => scene.SceneId, scene => scene.Text, StringComparer.Ordinal);
        var missing = storedPlan.Plan.Scenes
            .Where(scene => !byId.ContainsKey(scene.Id))
            .Select(scene => scene.Id)
            .ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException(
                $"Scenes {string.Join(", ", missing)} have no generated text; run "
                + "'episode generate' before rendering dialogue.");
        }

        var artifacts = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));
        var snapshot = await artifacts
            .LoadSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var recordId = Path.GetFileName(outline.Directory);
        var sources = new List<VoiceSceneSource>(storedPlan.Plan.Scenes.Count);
        foreach (var scene in storedPlan.Plan.Scenes)
        {
            var text = byId[scene.Id];
            var family = DraftArtifactFamily.For(
                outline.Scope.EpisodeId,
                $"{ArtifactTypes.Scene}-{scene.Number.ToString(CultureInfo.InvariantCulture)}");
            var hash = ArtifactContentHash.OfText(text);
            var node = snapshot.Graph.Versions(family).LastOrDefault(candidate =>
                string.Equals(candidate.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(candidate.ContentHash, hash, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Scene '{scene.Id}' has no graph node; run 'episode generate' first.");
            sources.Add(new VoiceSceneSource(
                scene.Id,
                scene.Number,
                text,
                scene.CharacterIds,
                node.Ref));
        }

        var casting = (await new VoiceCastingStore(workspace.Project.Directory)
                .LoadAsync(cancellationToken)
                .ConfigureAwait(false))
            .Casting;
        var lexiconStore = new PronunciationLexiconStore(workspace.Project.Directory);
        var lexicon = lexiconStore.Exists()
            ? (await lexiconStore.LoadAsync(cancellationToken).ConfigureAwait(false)).Lexicon
            : PronunciationLexicon.Create(Array.Empty<LexiconEntry>());

        var result = await new ProjectVoiceRunner(
                new ProjectMediaRunner(
                    _client, workspace.Project.Directory, _clock),
                artifacts,
                workspace.Project.Directory)
            .RunAsync(
                casting,
                lexicon,
                sources,
                outline.Scope.EpisodeId,
                lineId,
                allLines,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"voice={result.Lines.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"cached={result.CacheHits}").ConfigureAwait(false);
        foreach (var line in result.Lines)
        {
            var suffix = line.Status == "failed"
                ? $" error={line.Error}"
                : $" path={line.Record?.Path} duration={Number(line.Record?.DurationSeconds)}";
            await output.WriteLineAsync($"line={line.LineId} status={line.Status}{suffix}")
                .ConfigureAwait(false);
        }

        return ExitCode(result);
    }

    /// <summary>
    /// Invalid casting or dialogue is an input error (3); a failed engine call is
    /// a service error (4).
    /// </summary>
    public static int ExitCode(VoiceRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.HasInvalidData)
        {
            return 3;
        }

        return result.FailedCount == 0 ? 0 : 4;
    }

    private static string Number(double? value) =>
        value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "0";
}
