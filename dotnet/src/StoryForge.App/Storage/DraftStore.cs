using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage;

/// <summary>
/// Writes one directory per drafting run: <c>draft.md</c> for the text,
/// <c>record.json</c> for the brief, provenance, lint result, prompt version and
/// content manifest, and <c>outline.md</c> plus one <c>scene-NN.md</c> per scene.
/// The plan stage is written first, with <c>plan-stage.json</c>, so it survives a
/// later draft-stage failure. A new draft is assembled in a staging directory and
/// renamed into place, and the record is written through a temporary file, so the
/// record is the only commit marker and a crash leaves either no draft or a
/// complete one.
/// </summary>
/// <remarks>
/// Files are deliberate for now. History, diffing and comparison need no schema,
/// and the record shape can settle before a database commits to it.
/// </remarks>
public sealed partial class DraftStore
{
    private const string TextFileName = "draft.md";
    private const string OutlineFileName = "outline.md";
    private const string SceneFilePrefix = "scene-";
    private const string RecordFileName = "record.json";
    private const string PendingRecordFileName = RecordFileName + ".pending";
    private const string PlanStageFileName = "plan-stage.json";

    /// <summary>Owner-only mode for a record directory on Unix.</summary>
    private const UnixFileMode OwnerDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Owner-only mode for an artifact file on Unix.</summary>
    private const UnixFileMode OwnerFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions RecordEditOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _root;
    private readonly int _maxDraftBytes;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _recordLocks =
        new(StringComparer.Ordinal);

    /// <summary>Absolute directory that records are written to and read from.</summary>
    public string Directory => _root;

    public DraftStore(DraftStoreOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        if (string.IsNullOrWhiteSpace(options.Directory))
        {
            throw new ArgumentException("A drafts directory is required.", nameof(options));
        }

        if (options.MaxDraftBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), options.MaxDraftBytes, "MaxDraftBytes must be positive.");
        }

        _root = Path.GetFullPath(options.Directory);
        _maxDraftBytes = options.MaxDraftBytes;
        _clock = clock;
    }

    /// <summary>Writes a flat draft and its record, returning where they landed.</summary>
    public Task<StoredDraft> SaveAsync(
        EpisodeBrief brief,
        EpisodeDraft draft,
        LintReport lint,
        string promptVersion,
        IReadOnlyList<DraftAttempt>? attempts = null,
        CancellationToken cancellationToken = default) =>
        SaveAsync(
            brief,
            draft,
            lint,
            promptVersion,
            attempts,
            DraftRecordScope.Flat,
            cancellationToken);

    /// <summary>
    /// Writes a draft record with its validated scope. Identity is attached
    /// separately, after the artifact graph has accepted the node.
    /// </summary>
    public Task<StoredDraft> SaveAsync(
        EpisodeBrief brief,
        EpisodeDraft draft,
        LintReport lint,
        string promptVersion,
        IReadOnlyList<DraftAttempt>? attempts,
        DraftRecordScope scope,
        CancellationToken cancellationToken = default) =>
        SaveAsync(
            brief, draft, lint, promptVersion, attempts, scope,
            artifacts: null, cancellationToken);

    /// <summary>
    /// Writes a draft record with its validated scope and, when supplied, the
    /// planned outline and scene files. The artifacts are written before the
    /// record so a failed artifact write does not leave a record without them.
    /// </summary>
    public Task<StoredDraft> SaveAsync(
        EpisodeBrief brief,
        EpisodeDraft draft,
        LintReport lint,
        string promptVersion,
        IReadOnlyList<DraftAttempt>? attempts,
        DraftRecordScope scope,
        EpisodeArtifacts? artifacts,
        CancellationToken cancellationToken = default) =>
        SaveCoreAsync(
            brief,
            draft,
            lint,
            promptVersion,
            attempts,
            scope,
            artifacts,
            planStage: null,
            cancellationToken);

    /// <summary>
    /// Completes a run whose plan stage is already on disk. The draft and record
    /// are written into the same directory, so a plan that survived a failed draft
    /// is not duplicated or overwritten.
    /// </summary>
    public Task<StoredDraft> SaveAsync(
        EpisodeBrief brief,
        EpisodeDraft draft,
        LintReport lint,
        string promptVersion,
        IReadOnlyList<DraftAttempt>? attempts,
        DraftRecordScope scope,
        StoredPlanStage planStage,
        CancellationToken cancellationToken = default) =>
        SaveCoreAsync(
            brief,
            draft,
            lint,
            promptVersion,
            attempts,
            scope,
            planStage.Artifacts,
            planStage,
            cancellationToken);

    /// <summary>
    /// Writes the plan stage before drafting starts. The plan files and stage
    /// metadata are durable even if the later draft stage fails or is cancelled.
    /// </summary>
    public async Task<StoredPlanStage> SavePlanStageAsync(
        EpisodeArtifacts artifacts,
        GenerationStageProvenance provenance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(provenance);

        if (provenance.Stage != GenerationStageKind.Plan)
        {
            throw new ArgumentException(
                "The stored plan stage must have the Plan stage kind.", nameof(provenance));
        }

        if (string.IsNullOrWhiteSpace(provenance.PromptVersion)
            || string.IsNullOrWhiteSpace(provenance.PromptHash))
        {
            throw new ArgumentException(
                "The plan stage requires a prompt version and hash.", nameof(provenance));
        }

        if (artifacts.Scenes.Count == 0)
        {
            throw new ArgumentException(
                "Episode artifacts require at least one scene.", nameof(artifacts));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var now = _clock.GetUtcNow();
        var directory = UniqueDirectory(now, provenance.RequestId);
        var staging = directory + ".tmp-" + Guid.NewGuid().ToString("N");
        CreateOwnerOnlyDirectory(staging);

        try
        {
            await WriteEpisodeArtifactsAsync(staging, artifacts, cancellationToken)
                .ConfigureAwait(false);

            var stagePath = Path.Combine(staging, PlanStageFileName);
            await WriteOwnerOnlyTextAsync(
                    stagePath,
                    JsonSerializer.Serialize(ToStageDocument(provenance), JsonOptions),
                    cancellationToken)
                .ConfigureAwait(false);

            System.IO.Directory.Move(staging, directory);
            return new StoredPlanStage(
                directory,
                Path.Combine(directory, PlanStageFileName),
                artifacts);
        }
        catch
        {
            if (System.IO.Directory.Exists(staging))
            {
                System.IO.Directory.Delete(staging, recursive: true);
            }

            throw;
        }
    }

    /// <summary>
    /// Loads a persisted plan stage so a resumed job can draft without calling
    /// the planner again. The directory is constrained to this store.
    /// </summary>
    /// <exception cref="FileNotFoundException">The stage is not on disk.</exception>
    /// <exception cref="InvalidDataException">The stage is incomplete or has another kind.</exception>
    public async Task<StoredPlanStage> LoadPlanStageAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var path = Path.GetFullPath(directory);
        var root = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Plan stage '{directory}' is outside '{_root}'.", nameof(directory));
        }

        var stagePath = Path.Combine(path, PlanStageFileName);
        if (!File.Exists(stagePath))
        {
            throw new FileNotFoundException(
                $"Plan stage '{stagePath}' does not exist.", stagePath);
        }

        StoredStageDocument stageDocument;
        try
        {
            var json = await File.ReadAllTextAsync(stagePath, cancellationToken)
                .ConfigureAwait(false);
            stageDocument = JsonSerializer.Deserialize<StoredStageDocument>(json, JsonOptions)
                ?? throw new InvalidDataException($"Plan stage '{stagePath}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read plan stage '{stagePath}': {exception.Message}", exception);
        }

        var provenance = FromStageDocument(stageDocument);
        if (provenance.Stage != GenerationStageKind.Plan)
        {
            throw new InvalidDataException(
                $"Plan stage '{stagePath}' has stage '{provenance.Stage}'.");
        }

        EpisodePromptVersions.EnsureAvailable(
            GenerationStageKind.Plan,
            provenance.PromptVersion,
            "Stored plan stage");

        var outlinePath = Path.Combine(path, OutlineFileName);
        if (!File.Exists(outlinePath))
        {
            throw new InvalidDataException(
                $"Plan stage '{stagePath}' has no outline file.");
        }

        var scenes = System.IO.Directory
            .EnumerateFiles(path, SceneFilePrefix + "*.md", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
            .Select(file => File.ReadAllTextAsync(file, cancellationToken))
            .ToArray();
        if (scenes.Length == 0)
        {
            throw new InvalidDataException(
                $"Plan stage '{stagePath}' has no scene files.");
        }

        var sceneTexts = await Task.WhenAll(scenes).ConfigureAwait(false);
        return new StoredPlanStage(
            path,
            stagePath,
            new EpisodeArtifacts
            {
                Outline = await File.ReadAllTextAsync(outlinePath, cancellationToken)
                    .ConfigureAwait(false),
                Scenes = sceneTexts,
            });
    }

    private async Task<StoredDraft> SaveCoreAsync(
        EpisodeBrief brief,
        EpisodeDraft draft,
        LintReport lint,
        string promptVersion,
        IReadOnlyList<DraftAttempt>? attempts,
        DraftRecordScope scope,
        EpisodeArtifacts? artifacts,
        StoredPlanStage? planStage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(lint);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptVersion);
        ArgumentNullException.ThrowIfNull(scope);

        var effectiveArtifacts = planStage?.Artifacts ?? artifacts;
        if (effectiveArtifacts is not null && effectiveArtifacts.Scenes.Count == 0)
        {
            throw new ArgumentException(
                "Episode artifacts require at least one scene.", nameof(artifacts));
        }

        var textBytes = Encoding.UTF8.GetByteCount(draft.Text);
        if (textBytes > _maxDraftBytes)
        {
            throw new DraftLimitExceededException(
                $"Draft text is {textBytes} bytes, above the {_maxDraftBytes}-byte store limit.");
        }

        var now = _clock.GetUtcNow();
        var directory = planStage?.Directory ?? UniqueDirectory(now, draft.RequestId);
        EnsureWritableDirectory(directory);

        var textPath = Path.Combine(directory, TextFileName);
        var recordPath = Path.Combine(directory, RecordFileName);

        var record = new DraftRecord
        {
            Id = Path.GetFileName(directory),
            CreatedAt = now,
            PromptVersion = promptVersion,
            ProjectId = scope.ProjectId,
            EpisodeId = scope.EpisodeId,
            ArtifactType = scope.ArtifactType,
            ParentArtifactId = scope.ParentArtifactId,
            ParentArtifactVersion = scope.ParentArtifactVersion,
            Files = BuildManifest(scope.ArtifactType, effectiveArtifacts),
            Brief = brief,
            Draft = draft,
            Lint = lint,
            Attempts = attempts ?? Array.Empty<DraftAttempt>(),
        };
        var recordJson = JsonSerializer.Serialize(ToDocument(record, TextFileName), JsonOptions);

        if (planStage is null)
        {
            // The draft only becomes visible when its directory is renamed into
            // place, so a failure or cancellation at any write leaves nothing
            // for a list, resume or diff to pick up.
            var staging = directory + ".tmp-" + Guid.NewGuid().ToString("N");
            CreateOwnerOnlyDirectory(staging);
            // Re-check after creation: a link that won the name race would now
            // exist and must not receive the files.
            EnsureWritableDirectory(staging);
            try
            {
                await WriteOwnerOnlyTextAsync(
                        Path.Combine(staging, TextFileName),
                        draft.Text,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (effectiveArtifacts is not null)
                {
                    await WriteEpisodeArtifactsAsync(
                            staging, effectiveArtifacts, cancellationToken)
                        .ConfigureAwait(false);
                }

                // The commit marker stays pending inside the staging directory,
                // so a crash before the rename cannot expose a draft by listing.
                await WriteRecordTextAsync(
                        Path.Combine(staging, PendingRecordFileName),
                        recordJson,
                        replace: false,
                        cancellationToken)
                    .ConfigureAwait(false);

                System.IO.Directory.Move(staging, directory);
                File.Move(Path.Combine(directory, PendingRecordFileName), recordPath);
            }
            catch
            {
                if (System.IO.Directory.Exists(staging))
                {
                    System.IO.Directory.Delete(staging, recursive: true);
                }

                throw;
            }

            return new StoredDraft(directory, recordPath, textPath, record);
        }

        // A resumed plan stage keeps the directory it already owns, so the two
        // files cannot be swapped as a directory. The draft and the record are
        // each replaced atomically and the record goes last; a crash between the
        // two leaves the directory listed under its previous record, which is the
        // accepted limit of re-completing a run in place.
        await WriteTextAtomicallyAsync(textPath, draft.Text, cancellationToken)
            .ConfigureAwait(false);
        await WriteRecordTextAsync(recordPath, recordJson, replace: true, cancellationToken)
            .ConfigureAwait(false);

        return new StoredDraft(directory, recordPath, textPath, record);
    }

    private static IReadOnlyList<DraftRecordFile> BuildManifest(
        string draftArtifactType,
        EpisodeArtifacts? artifacts)
    {
        var files = new List<DraftRecordFile>
        {
            new(draftArtifactType, TextFileName),
        };

        if (artifacts is null)
        {
            return files;
        }

        files.Add(new(ArtifactTypes.Outline, OutlineFileName));
        for (var index = 0; index < artifacts.Scenes.Count; index++)
        {
            files.Add(new(ArtifactTypes.Scene, SceneFileName(index), index + 1));
        }

        return files;
    }

    private static async Task WriteEpisodeArtifactsAsync(
        string directory,
        EpisodeArtifacts artifacts,
        CancellationToken cancellationToken)
    {
        await WriteOwnerOnlyTextAsync(
                Path.Combine(directory, OutlineFileName),
                artifacts.Outline,
                cancellationToken)
            .ConfigureAwait(false);

        for (var index = 0; index < artifacts.Scenes.Count; index++)
        {
            await WriteOwnerOnlyTextAsync(
                    Path.Combine(directory, SceneFileName(index)),
                    artifacts.Scenes[index],
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static string SceneFileName(int index) =>
        $"{SceneFilePrefix}{(index + 1).ToString("00", CultureInfo.InvariantCulture)}.md";

    /// <summary>
    /// Attaches a draft's own graph identity to a record after its graph node and
    /// edges have been committed. The record is replaced atomically, so a failed
    /// graph write leaves the record readable and without identity.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The scope is flat, does not match the record, or the artifact belongs to
    /// another draft family.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The record already has an artifact identity.
    /// </exception>
    /// <exception cref="InvalidDataException">The record cannot be read.</exception>
    public async Task<StoredDraft> AttachArtifactAsync(
        StoredDraft stored,
        DraftRecordScope scope,
        ArtifactRef artifact,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(artifact);

        if (scope.ProjectId is null)
        {
            throw new ArgumentException(
                "An artifact identity requires a project scope.", nameof(scope));
        }

        var family = DraftArtifactFamily.For(scope.EpisodeId, scope.ArtifactType);
        if (!string.Equals(artifact.ArtifactId, family, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Artifact '{artifact}' does not belong to draft family '{family}'.",
                nameof(artifact));
        }

        if (!string.Equals(stored.Record.ProjectId, scope.ProjectId, StringComparison.Ordinal)
            || !string.Equals(stored.Record.EpisodeId, scope.EpisodeId, StringComparison.Ordinal)
            || !string.Equals(stored.Record.ArtifactType, scope.ArtifactType, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The draft record does not match the supplied scope.", nameof(scope));
        }

        if (stored.Record.ArtifactId is not null || stored.Record.ArtifactVersion is not null)
        {
            throw new InvalidOperationException(
                $"Draft record '{stored.Record.Id}' already has an artifact identity.");
        }

        await AttachArtifactAsync(
                stored.Record.Id,
                scope.ProjectId,
                scope.EpisodeId,
                scope.ArtifactType,
                artifact,
                cancellationToken)
            .ConfigureAwait(false);

        return stored with
        {
            Record = stored.Record with
            {
                ArtifactId = artifact.ArtifactId,
                ArtifactVersion = artifact.Version,
            },
        };
    }

    /// <summary>
    /// Attaches an artifact identity to a record by id, validating the record's
    /// scope against the graph before writing. Repeating the same identity is
    /// idempotent so a crash between graph commit and record attach can be repaired.
    /// </summary>
    /// <exception cref="ArgumentException">The record scope does not match.</exception>
    /// <exception cref="InvalidOperationException">The record has another identity.</exception>
    public async Task AttachArtifactAsync(
        string recordId,
        string projectId,
        string? episodeId,
        string artifactType,
        ArtifactRef artifact,
        CancellationToken cancellationToken = default)
    {
        await WithRecordLockAsync(
                recordId,
                () => AttachArtifactCoreAsync(
                    recordId,
                    projectId,
                    episodeId,
                    artifactType,
                    artifact,
                    cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task AttachArtifactCoreAsync(
        string recordId,
        string projectId,
        string? episodeId,
        string artifactType,
        ArtifactRef artifact,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactType);
        ArgumentNullException.ThrowIfNull(artifact);

        var family = DraftArtifactFamily.For(episodeId, artifactType);
        if (!string.Equals(artifact.ArtifactId, family, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Artifact '{artifact}' does not belong to draft family '{family}'.",
                nameof(artifact));
        }

        var recordPath = RecordPath(recordId);
        var record = await ReadRecordObjectAsync(recordPath, cancellationToken)
            .ConfigureAwait(false);
        var storedArtifactType = OptionalNodeString(record, "artifactType");
        if (!string.Equals(OptionalNodeString(record, "projectId"), projectId, StringComparison.Ordinal)
            || !string.Equals(
                OptionalNodeString(record, "episodeId"), episodeId, StringComparison.Ordinal)
            || (storedArtifactType is not null
                && !string.Equals(
                    storedArtifactType, artifactType, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"Draft record '{recordId}' does not match the supplied scope.",
                nameof(recordId));
        }

        var existingId = OptionalNodeString(record, "artifactId");
        var existingVersion = OptionalNodeInt(record, "artifactVersion");
        if (existingId is not null || existingVersion is not null)
        {
            if (string.Equals(existingId, artifact.ArtifactId, StringComparison.Ordinal)
                && existingVersion == artifact.Version)
            {
                return;
            }

            throw new InvalidOperationException(
                $"Draft record '{recordId}' already has an artifact identity.");
        }

        record["artifactId"] = artifact.ArtifactId;
        record["artifactVersion"] = artifact.Version;
        await WriteRecordObjectAsync(recordPath, record, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Reads and validates the brief stored in a record.</summary>
    /// <exception cref="FileNotFoundException">No record has that id.</exception>
    /// <exception cref="InvalidDataException">The record or brief cannot be read.</exception>
    public async Task<EpisodeBrief> ReadBriefAsync(
        string recordId,
        CancellationToken cancellationToken = default)
    {
        var recordPath = RecordPath(recordId);
        var record = await ReadRecordObjectAsync(recordPath, cancellationToken)
            .ConfigureAwait(false);
        if (record["brief"] is not JsonObject brief)
        {
            throw new InvalidDataException(
                $"Draft record '{recordPath}' has no brief object.");
        }

        try
        {
            var length = brief["length"] as JsonObject;
            var cast = (brief["cast"] as JsonArray)?.OfType<JsonObject>().Select(member =>
                CastMember.Create(
                    RequiredNodeString(member, "name"),
                    OptionalNodeString(member, "role"),
                    OptionalNodeString(member, "description")));

            return EpisodeBrief.Create(
                RequiredNodeString(brief, "title"),
                RequiredNodeString(brief, "premise"),
                OptionalNodeString(brief, "tone"),
                length is null
                    ? null
                    : new EpisodeLength(
                        OptionalNodeInt(length, "targetMinutes"),
                        OptionalNodeInt(length, "targetWords")),
                NodeStrings(brief, "constraints"),
                cast,
                NodeStrings(brief, "bannedTerms"),
                NodeStrings(brief, "requiredMentions"),
                OptionalNodeInt(brief, "maxScenes"));
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException(
                $"Cannot read the brief in draft record '{recordPath}': {exception.Message}",
                exception);
        }
    }

    /// <summary>Reads a record's content manifest; older records have an empty one.</summary>
    /// <exception cref="FileNotFoundException">No record has that id.</exception>
    /// <exception cref="InvalidDataException">The record or manifest cannot be read.</exception>
    public async Task<IReadOnlyList<DraftRecordFile>> ReadManifestAsync(
        string recordId,
        CancellationToken cancellationToken = default)
    {
        var recordPath = RecordPath(recordId);
        if (!File.Exists(recordPath))
        {
            throw new FileNotFoundException(
                $"No draft record '{recordId}' under '{_root}'.", recordPath);
        }

        try
        {
            using var document = JsonDocument.Parse(
                await ReadRecordTextAsync(recordPath, cancellationToken).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("files", out var files)
                || files.ValueKind != JsonValueKind.Array)
            {
                return LegacyManifest(document.RootElement);
            }

            var manifest = new List<DraftRecordFile>();
            foreach (var file in files.EnumerateArray())
            {
                var artifactType = file.GetProperty("artifactType").GetString();
                var fileName = file.GetProperty("fileName").GetString();
                if (string.IsNullOrWhiteSpace(artifactType)
                    || string.IsNullOrWhiteSpace(fileName))
                {
                    throw new InvalidDataException(
                        $"Draft record '{recordPath}' has an incomplete file entry.");
                }

                int? scene = null;
                if (file.TryGetProperty("scene", out var sceneElement))
                {
                    if (sceneElement.ValueKind != JsonValueKind.Number)
                    {
                        throw new InvalidDataException(
                            $"Draft record '{recordPath}' has an invalid scene number.");
                    }

                    scene = sceneElement.GetInt32();
                }

                manifest.Add(new DraftRecordFile(artifactType, fileName, scene));
            }

            return manifest;
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException)
        {
            throw new InvalidDataException(
                $"Cannot read draft record '{recordPath}': {exception.Message}", exception);
        }
    }

    private static IReadOnlyList<DraftRecordFile> LegacyManifest(JsonElement record)
    {
        if (!record.TryGetProperty("draft", out var draft)
            || draft.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<DraftRecordFile>();
        }

        var textFile = draft.TryGetProperty("textFile", out var textFileElement)
            && textFileElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(textFileElement.GetString())
                ? textFileElement.GetString()!
                : "draft.md";
        var artifactType = record.TryGetProperty("artifactType", out var type)
            && type.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(type.GetString())
                ? type.GetString()!
                : DraftRecord.EpisodeDraftArtifactType;

        return new[] { new DraftRecordFile(artifactType, textFile) };
    }

    /// <summary>
    /// Reads one content file listed in a record manifest, rejecting unlisted
    /// paths and paths that escape the record directory.
    /// </summary>
    /// <exception cref="ArgumentException">The file is not listed in the record.</exception>
    /// <exception cref="FileNotFoundException">The content file does not exist.</exception>
    public async Task<string> ReadArtifactFileAsync(
        string recordId,
        DraftRecordFile file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(file.FileName);

        var manifest = await ReadManifestAsync(recordId, cancellationToken).ConfigureAwait(false);
        if (!manifest.Contains(file))
        {
            throw new ArgumentException(
                $"'{file.FileName}' is not listed in draft record '{recordId}'.",
                nameof(file));
        }

        var recordPath = RecordPath(recordId);
        var directory = Path.GetDirectoryName(recordPath)
            ?? throw new InvalidDataException(
                $"Draft record '{recordId}' has no directory.");
        var root = directory.EndsWith(Path.DirectorySeparatorChar)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(directory, file.FileName));

        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"'{file.FileName}' is not inside draft record '{recordId}'.",
                nameof(file));
        }

        ArtifactTextLimit.EnsureFileSize(path);
        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a human rating into an existing record, leaving every other field
    /// untouched. The file is replaced atomically so a rating cannot truncate a
    /// record.
    /// </summary>
    /// <exception cref="FileNotFoundException">No record has that id.</exception>
    /// <exception cref="InvalidDataException">The record cannot be read.</exception>
    public async Task<StoredRating> RateAsync(
        string recordId,
        int score,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        return await WithRecordLockAsync(
                recordId,
                () => RateCoreAsync(recordId, score, notes, cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Serialises this process's read-modify-write of one record, so a rating and
    /// an identity attach cannot drop each other's edit.
    /// </summary>
    private async Task WithRecordLockAsync(
        string recordId,
        Func<Task> action,
        CancellationToken cancellationToken)
    {
        await WithRecordLockAsync<bool>(
                recordId,
                async () =>
                {
                    await action().ConfigureAwait(false);
                    return true;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<T> WithRecordLockAsync<T>(
        string recordId,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        var gate = _recordLocks.GetOrAdd(recordId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<StoredRating> RateCoreAsync(
        string recordId,
        int score,
        string? notes,
        CancellationToken cancellationToken)
    {
        var recordPath = RecordPath(recordId);
        if (!File.Exists(recordPath))
        {
            throw new FileNotFoundException(
                $"No draft record '{recordId}' under '{_root}'.", recordPath);
        }

        var record = await ReadRecordObjectAsync(recordPath, cancellationToken)
            .ConfigureAwait(false);

        var rating = new DraftRating(score, notes, _clock.GetUtcNow());
        var ratingNode = new JsonObject
        {
            ["score"] = rating.Score,
            ["ratedAt"] = rating.RatedAt,
        };
        if (rating.Notes is not null)
        {
            ratingNode["notes"] = rating.Notes;
        }

        record["rating"] = ratingNode;
        await WriteRecordObjectAsync(recordPath, record, cancellationToken)
            .ConfigureAwait(false);

        return new StoredRating(recordPath, rating);
    }

    /// <summary>Reads a human rating, or null when the record has none.</summary>
    public async Task<DraftRating?> ReadRatingAsync(
        string recordId,
        CancellationToken cancellationToken = default)
    {
        var recordPath = RecordPath(recordId);
        if (!File.Exists(recordPath))
        {
            throw new FileNotFoundException(
                $"No draft record '{recordId}' under '{_root}'.", recordPath);
        }

        var record = await ReadRecordObjectAsync(recordPath, cancellationToken)
            .ConfigureAwait(false);
        if (record["rating"] is not JsonObject rating)
        {
            return null;
        }

        var score = rating["score"]?.GetValue<int>()
            ?? throw new InvalidDataException(
                $"Draft record '{recordId}' has a rating without a score.");
        var ratedAt = rating["ratedAt"]?.GetValue<DateTimeOffset>()
            ?? throw new InvalidDataException(
                $"Draft record '{recordId}' has a rating without a timestamp.");
        var notes = rating["notes"]?.GetValue<string>();
        try
        {
            return new DraftRating(score, notes, ratedAt);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"Draft record '{recordId}' has an invalid rating: {exception.Message}",
                exception);
        }
    }

    private static async Task<JsonObject> ReadRecordObjectAsync(
        string recordPath,
        CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(
                    await ReadRecordTextAsync(recordPath, cancellationToken)
                        .ConfigureAwait(false))
                as JsonObject
                ?? throw new InvalidDataException(
                    $"Draft record '{recordPath}' is not a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read draft record '{recordPath}': {exception.Message}", exception);
        }
    }

    private static async Task WriteRecordObjectAsync(
        string recordPath,
        JsonObject record,
        CancellationToken cancellationToken) =>
        await WriteRecordTextAsync(
                recordPath,
                record.ToJsonString(RecordEditOptions),
                replace: true,
                cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Writes a record through a temporary file this writer creates exclusively,
    /// then renames it into place. The record is the commit marker, so it is
    /// never visible half-written and cannot be written through a planted link.
    /// </summary>
    private static async Task WriteRecordTextAsync(
        string recordPath,
        string json,
        bool replace,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(recordPath)
            ?? throw new InvalidDataException(
                $"Draft record '{recordPath}' has no directory.");
        var temporary = Path.Combine(
            directory, $"{Path.GetFileName(recordPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = CreateOwnerOnlyStream(
                temporary,
                FileMode.CreateNew,
                FileShare.None,
                FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(stream))
            {
                await writer.WriteAsync(json.AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (replace)
            {
                await ReplaceWithRetryAsync(temporary, recordPath, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                File.Move(temporary, recordPath, overwrite: false);
            }
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temporary file is harmless; never mask the real
                // failure with a second one.
            }
        }
    }

    /// <summary>
    /// Replaces the record, retrying the few transient failures another process
    /// can cause by holding the destination open at that instant.
    /// </summary>
    private static async Task ReplaceWithRetryAsync(
        string temporary,
        string recordPath,
        CancellationToken cancellationToken)
    {
        const int attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, recordPath, overwrite: true);
                return;
            }
            catch (Exception exception) when (
                attempt < attempts
                && exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(10 * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private string RecordPath(string recordId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordId);

        if (recordId is "." or ".."
            || Path.GetFileName(recordId) != recordId
            || recordId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(
                $"'{recordId}' is not a draft record id.", nameof(recordId));
        }

        EnsureRecordDirectoryIsDirect(Path.Combine(_root, recordId), recordId);

        var root = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(_root, recordId, RecordFileName));

        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ArgumentException(
                $"'{recordId}' is not a draft record id.", nameof(recordId));
    }

    /// <summary>
    /// Largest record file the store reads. A record is metadata plus a brief and
    /// the draft lives in its own file, so a real record stays far below this.
    /// </summary>
    public const int MaxRecordBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Reads a record without trusting its size: a shared drafts tree can hold
    /// anything under the name <c>record.json</c>.
    /// </summary>
    /// <exception cref="InvalidDataException">The record is larger than the limit.</exception>
    internal static async Task<string> ReadRecordTextAsync(
        string recordPath,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            recordPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream
            .ReadAsync(chunk, cancellationToken)
            .ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxRecordBytes)
            {
                throw new InvalidDataException(
                    $"Draft record '{recordPath}' is larger than the 4 MiB limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>
    /// Enumerates record files below <paramref name="root"/> without entering a
    /// linked directory, so a shared or untrusted tree cannot extend the scan
    /// outside it.
    /// </summary>
    internal static IEnumerable<string> EnumerateRecordFiles(string root) =>
        System.IO.Directory.EnumerateFiles(
            root,
            RecordFileName,
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip =
                    FileAttributes.Hidden
                    | FileAttributes.System
                    | FileAttributes.ReparsePoint,
            });

    /// <summary>
    /// Refuses a record directory that redirects elsewhere. A symbolic link or
    /// Windows junction can point outside the store, and resolving it would read
    /// or write wherever it targets.
    /// </summary>
    private static void EnsureRecordDirectoryIsDirect(string directory, string recordId)
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return;
        }

        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                $"Draft record '{recordId}' is a link; refusing to use it.");
        }
    }

    /// <summary>
    /// Refuses a draft directory that is, or runs through, a link. The store's
    /// own root is trusted (a temp directory on macOS is reached through one),
    /// so it is resolved to its final target first; every component written
    /// below it must be a real directory.
    /// </summary>
    /// <remarks>
    /// The check and the write are separate operations, so a link created in
    /// that window is not caught. Staging names carry a random GUID and the
    /// staging directory is checked again after creation, which makes winning
    /// that race impractical rather than impossible.
    /// </remarks>
    /// <exception cref="ArgumentException">The directory is outside the store.</exception>
    /// <exception cref="InvalidDataException">The directory is a link.</exception>
    private void EnsureWritableDirectory(string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(_root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        // Relative containment, not string concatenation: a root that is itself
        // a filesystem root (``C:\``, ``/``, a UNC share) keeps its separator.
        var relative = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(relative)
            || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Draft directory '{directory}' is outside '{_root}'.", nameof(directory));
        }

        if (relative == ".")
        {
            return;
        }

        var current = RealRoot();
        foreach (var segment in relative.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if ((System.IO.Directory.Exists(current) || File.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    $"Draft directory '{directory}' is a link; refusing to use it.");
            }
        }
    }

    /// <summary>The root's final target, so a trusted root link is not rejected.</summary>
    private string RealRoot()
    {
        if (!System.IO.Directory.Exists(_root))
        {
            return _root;
        }

        try
        {
            return new DirectoryInfo(_root).ResolveLinkTarget(returnFinalTarget: true)?.FullName
                ?? _root;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return _root;
        }
    }

    /// <summary>
    /// Reads every record under <see cref="Directory"/> as a comparison row,
    /// oldest first. Records written before request parameters existed are read
    /// with those fields absent rather than rejected.
    /// </summary>
    /// <exception cref="InvalidDataException">A record cannot be read.</exception>
    public async Task<IReadOnlyList<DraftRecordSummary>> ReadSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(_root))
        {
            return Array.Empty<DraftRecordSummary>();
        }

        var files = EnumerateRecordFiles(_root)
            .OrderBy(path => path, StringComparer.Ordinal);

        var summaries = new List<DraftRecordSummary>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            summaries.Add(await ReadSummaryFileAsync(file, cancellationToken).ConfigureAwait(false));
        }

        return summaries
            .OrderBy(summary => summary.CreatedAt)
            .ThenBy(summary => summary.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reads one record as a comparison row, without requiring schema 7 fields.</summary>
    /// <exception cref="FileNotFoundException">No record has that id.</exception>
    /// <exception cref="InvalidDataException">The record cannot be read.</exception>
    public async Task<DraftRecordSummary> ReadSummaryAsync(
        string recordId,
        CancellationToken cancellationToken = default)
    {
        var recordPath = RecordPath(recordId);
        if (!File.Exists(recordPath))
        {
            throw new FileNotFoundException(
                $"No draft record '{recordId}' under '{_root}'.", recordPath);
        }

        return await ReadSummaryFileAsync(recordPath, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<DraftRecordSummary> ReadSummaryFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(
                await ReadRecordTextAsync(path, cancellationToken).ConfigureAwait(false));
            return ReadSummary(document.RootElement);
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException)
        {
            throw new InvalidDataException(
                $"Cannot read draft record '{path}': {exception.Message}", exception);
        }
    }

    private static DraftRecordSummary ReadSummary(JsonElement record)
    {
        var draft = record.GetProperty("draft");
        var lint = record.GetProperty("lint");
        var errors = 0;
        var warnings = 0;

        if (lint.TryGetProperty("findings", out var findings)
            && findings.ValueKind == JsonValueKind.Array)
        {
            foreach (var finding in findings.EnumerateArray())
            {
                var severity = finding.TryGetProperty("severity", out var value)
                    ? value.GetString()
                    : null;

                if (severity == "Error")
                {
                    errors++;
                }
                else if (severity == "Warning")
                {
                    warnings++;
                }
            }
        }

        int? maxTokens = null;
        if (record.TryGetProperty("request", out var request)
            && request.TryGetProperty("maxTokens", out var budget)
            && budget.ValueKind == JsonValueKind.Number)
        {
            maxTokens = budget.GetInt32();
        }

        int? rating = null;
        if (record.TryGetProperty("rating", out var ratingElement)
            && ratingElement.ValueKind == JsonValueKind.Object
            && ratingElement.TryGetProperty("score", out var scoreElement)
            && scoreElement.ValueKind == JsonValueKind.Number)
        {
            rating = scoreElement.GetInt32();
        }

        int? totalTokens = null;
        double? estimatedCostUsd = null;
        string? pricingModel = null;
        if (draft.TryGetProperty("usage", out var usage)
            && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("totalTokens", out var total)
                && total.ValueKind == JsonValueKind.Number)
            {
                totalTokens = total.GetInt32();
            }
            estimatedCostUsd = OptionalDouble(usage, "estimatedCostUsd");
            pricingModel = OptionalString(usage, "pricingModel");
        }

        double? durationMs = null;
        double? firstTokenMs = null;
        if (draft.TryGetProperty("timing", out var timing)
            && timing.ValueKind == JsonValueKind.Object)
        {
            durationMs = OptionalDouble(timing, "durationMs");
            firstTokenMs = OptionalDouble(timing, "firstTokenMs");
        }

        var engine = draft.TryGetProperty("engine", out var engineElement)
            && engineElement.ValueKind == JsonValueKind.Object
                ? engineElement
                : default;

        return new DraftRecordSummary
        {
            Id = RequiredString(record, "id"),
            CreatedAt = record.GetProperty("createdAt").GetDateTimeOffset(),
            Title = RequiredString(record.GetProperty("brief"), "title"),
            ProjectId = OptionalString(record, "projectId"),
            EpisodeId = OptionalString(record, "episodeId"),
            ArtifactType = OptionalString(record, "artifactType"),
            ArtifactId = OptionalString(record, "artifactId"),
            ArtifactVersion = OptionalInt(record, "artifactVersion"),
            ParentArtifactId = OptionalString(record, "parentArtifactId"),
            ParentArtifactVersion = OptionalInt(record, "parentArtifactVersion"),
            ProviderId = OptionalString(draft, "providerId"),
            ModelId = OptionalString(draft, "modelId"),
            WordCount = lint.GetProperty("wordCount").GetInt32(),
            TargetWordCount = lint.TryGetProperty("targetWordCount", out var target)
                ? target.GetInt32()
                : null,
            LintPassed = lint.GetProperty("passed").GetBoolean(),
            ErrorCount = errors,
            WarningCount = warnings,
            FinishReason = OptionalString(draft, "finishReason"),
            TotalTokens = totalTokens,
            EstimatedCostUsd = estimatedCostUsd,
            PricingModel = pricingModel,
            MaxTokens = maxTokens,
            DurationMs = durationMs,
            FirstTokenMs = firstTokenMs,
            ProviderVersion = OptionalString(engine, "providerVersion"),
            Backend = OptionalString(engine, "backend"),
            Device = OptionalString(engine, "device"),
            Rating = rating,
            PromptVersion = RequiredString(record, "promptVersion"),
        };
    }

    private static string RequiredString(JsonElement element, string name) =>
        OptionalString(element, name)
        ?? throw new InvalidOperationException($"The record has no '{name}'.");

    private static string? OptionalString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? OptionalDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static string RequiredNodeString(JsonObject element, string name) =>
        OptionalNodeString(element, name)
        ?? throw new InvalidOperationException($"The brief has no '{name}'.");

    private static IReadOnlyList<string> NodeStrings(JsonObject element, string name) =>
        (element[name] as JsonArray)?.OfType<JsonValue>()
            .Select(value => value.TryGetValue<string>(out var text) ? text : null)
            .Where(text => text is not null)
            .Select(text => text!)
            .ToArray()
        ?? Array.Empty<string>();

    private static string? OptionalNodeString(JsonObject element, string name) =>
        element[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : null;

    private static int? OptionalNodeInt(JsonObject element, string name) =>
        element[name] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : null;

    private static int? OptionalInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;

    /// <summary>
    /// Creates a record directory only its owner can enter. The mode applies to
    /// new directories; one that already exists is left as its owner set it, so
    /// a resumed stage or an upgrade never chmods a directory this process does
    /// not own. Windows has no Unix mode, so creation there is unchanged.
    /// </summary>
    private static void CreateOwnerOnlyDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateDirectory(directory);
            return;
        }

        System.IO.Directory.CreateDirectory(directory, OwnerDirectoryMode);
    }

    /// <summary>
    /// Opens a file only its owner can read. The mode is applied when the file is
    /// created, so there is no window where a default-permission file holds a
    /// brief or a draft.
    /// </summary>
    private static FileStream CreateOwnerOnlyStream(
        string path,
        FileMode mode,
        FileShare share,
        FileOptions options = FileOptions.None)
    {
        var streamOptions = new FileStreamOptions
        {
            Mode = mode,
            Access = FileAccess.Write,
            Share = share,
            BufferSize = 4096,
            Options = options,
        };
        if (!OperatingSystem.IsWindows())
        {
            streamOptions.UnixCreateMode = OwnerFileMode;
        }

        return new FileStream(path, streamOptions);
    }

    /// <summary>Writes an artifact only its owner can read.</summary>
    private static async Task WriteOwnerOnlyTextAsync(
        string path,
        string text,
        CancellationToken cancellationToken)
    {
        await using var stream = CreateOwnerOnlyStream(path, FileMode.Create, FileShare.Read);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private string UniqueDirectory(DateTimeOffset now, string requestId)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var baseName = $"{stamp}-{Suffix(requestId)}";
        var candidate = Path.Combine(_root, baseName);

        var attempt = 1;
        while (System.IO.Directory.Exists(candidate))
        {
            attempt++;
            candidate = Path.Combine(_root, $"{baseName}-{attempt.ToString(CultureInfo.InvariantCulture)}");
        }

        return candidate;
    }

    private static string Suffix(string requestId)
    {
        var cleaned = new string(requestId.Where(char.IsLetterOrDigit).ToArray());
        if (cleaned.Length == 0)
        {
            return "draft";
        }

        var tail = cleaned.Length <= 8 ? cleaned : cleaned[^8..];
        return tail.ToLowerInvariant();
    }

    private static StoredRecordDocument ToDocument(
        DraftRecord record,
        string textFile) => new(
        record.SchemaVersion,
        record.Id,
        record.CreatedAt,
        record.PromptVersion,
        record.ProjectId,
        record.EpisodeId,
        record.ArtifactType,
        record.ArtifactId,
        record.ArtifactVersion,
        record.ParentArtifactId,
        record.ParentArtifactVersion,
        new StoredRequestDocument(
            record.Draft.RequestedMaxTokens,
            record.Draft.RequestedProviderId,
            record.Draft.RequestedModelId,
            record.Draft.Temperature,
            record.Draft.Seed,
            record.Draft.PromptHash),
        record.Files.Count == 0 ? null : record.Files.ToArray(),
        new StoredBriefDocument(
            record.Brief.Title,
            record.Brief.Premise,
            record.Brief.Tone,
            record.Brief.Length is null
                ? null
                : new StoredLengthDocument(
                    record.Brief.Length.TargetMinutes,
                    record.Brief.Length.TargetWords),
            record.Brief.Cast
                .Select(member => new StoredCastDocument(member.Name, member.Role, member.Description))
                .ToArray(),
            record.Brief.Constraints.ToArray(),
            record.Brief.BannedTerms.ToArray(),
            record.Brief.RequiredMentions.ToArray(),
            record.Brief.MaxScenes),
        new StoredDraftDocument(
            record.Draft.ProviderId,
            record.Draft.ModelId,
            record.Draft.RequestId,
            record.Draft.FinishReason.ToString(),
            record.Draft.Usage is null
                ? null
                : new StoredUsageDocument(
                    record.Draft.Usage.PromptTokens,
                    record.Draft.Usage.CompletionTokens,
                    record.Draft.Usage.TotalTokens,
                    record.Draft.Usage.EstimatedCostUsd,
                    record.Draft.Usage.PricingModel),
            record.Draft.DurationMs is null && record.Draft.FirstTokenMs is null
                ? null
                : new StoredTimingDocument(
                    record.Draft.DurationMs,
                    record.Draft.FirstTokenMs),
            record.Draft.ProviderVersion is null
                && record.Draft.Backend is null
                && record.Draft.Device is null
                    ? null
                    : new StoredEngineDocument(
                        record.Draft.ProviderVersion,
                        record.Draft.Backend,
                        record.Draft.Device),
            record.Draft.CreatedAt,
            textFile,
            record.Draft.MaxDraftCharacters),
        record.Attempts.Count == 0
            ? null
            : record.Attempts.Select(attempt => new StoredAttemptDocument(
                attempt.Number,
                attempt.Kind,
                attempt.PromptVersion,
                attempt.RequestId,
                attempt.ProviderId,
                attempt.ModelId,
                attempt.FinishReason?.ToString(),
                attempt.Usage is null
                    ? null
                    : new StoredUsageDocument(
                        attempt.Usage.PromptTokens,
                        attempt.Usage.CompletionTokens,
                        attempt.Usage.TotalTokens,
                        attempt.Usage.EstimatedCostUsd,
                        attempt.Usage.PricingModel),
                attempt.PromptHash,
                attempt.Lint is null ? null : ToLintDocument(attempt.Lint),
                attempt.Failure is null
                    ? null
                    : new StoredAttemptFailureDocument(
                        attempt.Failure.Code,
                        attempt.Failure.Type,
                        attempt.Failure.Message,
                        attempt.Failure.RequestId,
                        attempt.Failure.ErrorCode,
                        attempt.Failure.StatusCode))).ToArray(),
        ToLintDocument(record.Lint));

    private static StoredStageDocument ToStageDocument(GenerationStageProvenance stage) => new(
        stage.Stage.ToString(),
        stage.PromptVersion,
        stage.PromptHash,
        stage.RequestId,
        stage.ProviderId,
        stage.ModelId,
        stage.FinishReason.ToString(),
        stage.Usage is null
            ? null
            : new StoredUsageDocument(
                stage.Usage.PromptTokens,
                stage.Usage.CompletionTokens,
                stage.Usage.TotalTokens,
                stage.Usage.EstimatedCostUsd,
                stage.Usage.PricingModel),
        stage.RequestedProviderId,
        stage.RequestedModelId,
        stage.RequestedMaxTokens,
        stage.Temperature,
        stage.Seed,
        stage.DurationMs is null && stage.FirstTokenMs is null
            ? null
            : new StoredTimingDocument(stage.DurationMs, stage.FirstTokenMs),
        stage.ProviderVersion is null && stage.Backend is null && stage.Device is null
            ? null
            : new StoredEngineDocument(stage.ProviderVersion, stage.Backend, stage.Device),
        stage.CreatedAt,
        stage.ArtifactTypes.ToArray());

    private static StoredLintDocument ToLintDocument(LintReport lint) => new(
        lint.Passed,
        lint.WordCount,
        lint.TargetWordCount,
        lint.Findings
            .Select(finding => new StoredFindingDocument(
                finding.Code,
                finding.Severity.ToString(),
                finding.Message))
            .ToArray());
}

internal sealed record StoredRecordDocument(
    int SchemaVersion,
    string Id,
    DateTimeOffset CreatedAt,
    string PromptVersion,
    string? ProjectId,
    string? EpisodeId,
    string ArtifactType,
    string? ArtifactId,
    int? ArtifactVersion,
    string? ParentArtifactId,
    int? ParentArtifactVersion,
    StoredRequestDocument? Request,
    IReadOnlyList<DraftRecordFile>? Files,
    StoredBriefDocument Brief,
    StoredDraftDocument Draft,
    IReadOnlyList<StoredAttemptDocument>? Attempts,
    StoredLintDocument Lint);

internal sealed record StoredRequestDocument(
    int? MaxTokens,
    string? ProviderId,
    string? ModelId,
    double? Temperature,
    int? Seed,
    string? PromptHash);

internal sealed record StoredStageDocument(
    string Stage,
    string PromptVersion,
    string PromptHash,
    string RequestId,
    string ProviderId,
    string ModelId,
    string FinishReason,
    StoredUsageDocument? Usage,
    string? RequestedProviderId,
    string? RequestedModelId,
    int? RequestedMaxTokens,
    double? Temperature,
    int? Seed,
    StoredTimingDocument? Timing,
    StoredEngineDocument? Engine,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> ArtifactTypes);

internal sealed record StoredBriefDocument(
    string Title,
    string Premise,
    string? Tone,
    StoredLengthDocument? Length,
    IReadOnlyList<StoredCastDocument> Cast,
    IReadOnlyList<string> Constraints,
    IReadOnlyList<string> BannedTerms,
    IReadOnlyList<string> RequiredMentions,
    int? MaxScenes);

internal sealed record StoredLengthDocument(int? TargetMinutes, int? TargetWords);

internal sealed record StoredCastDocument(string Name, string? Role, string? Description);

internal sealed record StoredDraftDocument(
    string ProviderId,
    string ModelId,
    string RequestId,
    string FinishReason,
    StoredUsageDocument? Usage,
    StoredTimingDocument? Timing,
    StoredEngineDocument? Engine,
    DateTimeOffset CreatedAt,
    string TextFile,
    int? MaxDraftCharacters);

internal sealed record StoredTimingDocument(double? DurationMs, double? FirstTokenMs);

internal sealed record StoredEngineDocument(
    string? ProviderVersion,
    string? Backend,
    string? Device);

internal sealed record StoredUsageDocument(
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    double? EstimatedCostUsd = null,
    string? PricingModel = null);

internal sealed record StoredAttemptDocument(
    int Number,
    string Kind,
    string PromptVersion,
    string? RequestId,
    string? ProviderId,
    string? ModelId,
    string? FinishReason,
    StoredUsageDocument? Usage,
    string? PromptHash,
    StoredLintDocument? Lint,
    StoredAttemptFailureDocument? Failure);

internal sealed record StoredAttemptFailureDocument(
    string Code,
    string Type,
    string Message,
    string? RequestId,
    string? ErrorCode,
    int? StatusCode);

internal sealed record StoredLintDocument(
    bool Passed,
    int WordCount,
    int? TargetWordCount,
    IReadOnlyList<StoredFindingDocument> Findings);

internal sealed record StoredFindingDocument(string Code, string Severity, string Message);
