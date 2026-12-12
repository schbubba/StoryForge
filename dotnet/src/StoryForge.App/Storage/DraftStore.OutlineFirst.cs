using System.Text.Json;
using System.Text.Json.Serialization;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage;

public sealed partial class DraftStore
{
    private const string OutlineStageFileName = "outline.json";
    private const string OutlineMarkdownFileName = "outline.md";
    private const string ScenePlanFileName = "scene-plan.json";
    private const string ScenePlanMarkdownFileName = "scene-plan.md";
    private const string SceneArtifactPrefix = "scene-";
    private const string AssemblyFileName = "assembly.json";
    private const string AssemblyDraftFileName = "draft.md";
    private const int OutlineSchemaVersion = 1;

    private static readonly JsonSerializerOptions OutlineJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// Writes a newly generated outline as a durable stage. The directory is
    /// staged as a whole so a failed write never leaves an outline that can be
    /// approved.
    /// </summary>
    public async Task<StoredEpisodeOutline> SaveOutlineStageAsync(
        EpisodeBrief brief,
        EpisodeOutline outline,
        OutlineReview review,
        GenerationStageProvenance provenance,
        DraftRecordScope scope,
        IReadOnlyList<string> allowedCharacterIds,
        IReadOnlyList<string> allowedLocationIds,
        IReadOnlyList<string> allowedProps,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(allowedCharacterIds);
        ArgumentNullException.ThrowIfNull(allowedLocationIds);
        ArgumentNullException.ThrowIfNull(allowedProps);

        if (review.Status != OutlineReviewStatus.Draft)
        {
            throw new ArgumentException(
                "A new outline stage must start in draft review state.", nameof(review));
        }

        if (provenance.Stage != GenerationStageKind.Outline)
        {
            throw new ArgumentException(
                "The stored outline stage must have the Outline stage kind.",
                nameof(provenance));
        }

        try
        {
            EpisodeOutlineValidator.ValidateStructure(outline, brief.MaxScenes);
        }
        catch (InvalidDataException exception)
        {
            throw new ArgumentException(exception.Message, nameof(outline), exception);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var now = _clock.GetUtcNow();
        var directory = UniqueDirectory(now, provenance.RequestId);
        var staging = directory + ".tmp-" + Guid.NewGuid().ToString("N");
        CreateOwnerOnlyDirectory(staging);

        try
        {
            var markdown = outline.RenderMarkdown();
            var outlineHash = ArtifactContentHash.OfText(markdown);
            var document = new StoredOutlineDocument(
                OutlineSchemaVersion,
                Path.GetFileName(directory),
                now,
                scope.ProjectId,
                scope.EpisodeId,
                ToBriefDocument(brief),
                outline,
                review,
                ToStageDocument(provenance),
                allowedCharacterIds.ToArray(),
                allowedLocationIds.ToArray(),
                allowedProps.ToArray(),
                outlineHash);

            await WriteOwnerOnlyTextAsync(
                    Path.Combine(staging, OutlineMarkdownFileName),
                    markdown,
                    cancellationToken)
                .ConfigureAwait(false);
            await WriteOutlineDocumentAsync(
                    staging,
                    document,
                    cancellationToken)
                .ConfigureAwait(false);

            System.IO.Directory.Move(staging, directory);
            return new StoredEpisodeOutline(
                directory,
                Path.Combine(directory, OutlineStageFileName),
                Path.Combine(directory, OutlineMarkdownFileName),
                brief,
                outline,
                review,
                allowedCharacterIds.ToArray(),
                allowedLocationIds.ToArray(),
                allowedProps.ToArray(),
                scope,
                outlineHash);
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

    /// <summary>Loads a stored outline by id.</summary>
    /// <exception cref="InvalidDataException">The outline is missing or unreadable.</exception>
    public async Task<StoredEpisodeOutline> LoadOutlineAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return await LoadOutlineAtAsync(ResolveOutlineDirectory(id), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Loads a stored outline from a directory the store already resolved. Used
    /// by internal callers that hold a directory; command input goes through
    /// <see cref="LoadOutlineAsync"/> so ids cannot name a path.
    /// </summary>
    /// <exception cref="InvalidDataException">The outline is missing or unreadable.</exception>
    internal async Task<StoredEpisodeOutline> LoadOutlineAtAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        directory = ResolveDraftDirectory(_root, directory, "Outline");
        var name = Path.GetFileName(directory);
        var document = await ReadOutlineDocumentAsync(directory, cancellationToken)
            .ConfigureAwait(false);

        EpisodeBrief brief;
        try
        {
            brief = FromBriefDocument(document.Brief);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"Outline '{name}' contains an unusable brief: {exception.Message}",
                exception);
        }

        if (document.Outline.Scenes.Count == 0)
        {
            throw new InvalidDataException($"Outline '{name}' has no scenes.");
        }

        return new StoredEpisodeOutline(
            directory,
            Path.Combine(directory, OutlineStageFileName),
            Path.Combine(directory, OutlineMarkdownFileName),
            brief,
            document.Outline,
            document.Review,
            document.AllowedCharacterIds,
            document.AllowedLocationIds,
            document.AllowedProps,
            new DraftRecordScope(
                document.ProjectId,
                document.EpisodeId,
                DraftRecord.EpisodeDraftArtifactType,
                null,
                null),
            document.OutlineHash);
    }

    /// <summary>Marks a draft outline approved.</summary>
    /// <exception cref="InvalidDataException">
    /// The outline is rejected or its stored data is unreadable.
    /// </exception>
    public async Task<StoredEpisodeOutline> ApproveOutlineAsync(
        string id,
        string approver,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approver);

        var directory = ResolveOutlineDirectory(id);
        var document = await ReadOutlineDocumentAsync(directory, cancellationToken)
            .ConfigureAwait(false);

        if (document.Review.Status == OutlineReviewStatus.Rejected)
        {
            throw new InvalidDataException(
                $"Outline '{document.Id}' was rejected and cannot be approved; "
                + "generate a new outline instead.");
        }

        if (document.Review.Status == OutlineReviewStatus.Approved)
        {
            return await LoadOutlineAsync(id, cancellationToken).ConfigureAwait(false);
        }

        var approved = new StoredOutlineDocument(
            document.SchemaVersion,
            document.Id,
            document.CreatedAt,
            document.ProjectId,
            document.EpisodeId,
            document.Brief,
            document.Outline,
            document.Review.Approve(approver, _clock.GetUtcNow(), notes),
            document.Provenance,
            document.AllowedCharacterIds,
            document.AllowedLocationIds,
            document.AllowedProps,
            document.OutlineHash);

        await WriteOutlineDocumentAsync(directory, approved, cancellationToken)
            .ConfigureAwait(false);
        return await LoadOutlineAtAsync(directory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks an outline rejected without changing its content.</summary>
    public async Task<StoredEpisodeOutline> RejectOutlineAsync(
        string id,
        string approver,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approver);

        var directory = ResolveOutlineDirectory(id);
        var document = await ReadOutlineDocumentAsync(directory, cancellationToken)
            .ConfigureAwait(false);

        if (document.Review.Status == OutlineReviewStatus.Rejected)
        {
            return await LoadOutlineAsync(id, cancellationToken).ConfigureAwait(false);
        }

        if (document.Review.Status == OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{document.Id}' is approved and cannot be rejected; "
                + "generate a new outline instead.");
        }

        var rejected = new StoredOutlineDocument(
            document.SchemaVersion,
            document.Id,
            document.CreatedAt,
            document.ProjectId,
            document.EpisodeId,
            document.Brief,
            document.Outline,
            document.Review.Reject(approver, _clock.GetUtcNow(), notes),
            document.Provenance,
            document.AllowedCharacterIds,
            document.AllowedLocationIds,
            document.AllowedProps,
            document.OutlineHash);

        await WriteOutlineDocumentAsync(directory, rejected, cancellationToken)
            .ConfigureAwait(false);
        return await LoadOutlineAtAsync(directory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a deterministic scene plan for an approved outline. A draft or
    /// rejected outline is refused.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The outline is not approved, or the plan does not match the stored outline.
    /// </exception>
    public async Task<StoredEpisodeScenePlan> SaveScenePlanAsync(
        StoredEpisodeOutline outline,
        EpisodeScenePlan plan,
        GenerationStageProvenance provenance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(provenance);

        var current = await LoadOutlineAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (current.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(current.Directory)}' is "
                + $"{current.Review.Status.ToString().ToLowerInvariant()}; approve it "
                + "before generating a scene plan.");
        }

        if (!string.Equals(outline.OutlineHash, current.OutlineHash, StringComparison.Ordinal)
            || outline.Review.Status != current.Review.Status)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(current.Directory)}' changed after it was loaded; "
                + "reload it before generating a scene plan.");
        }

        if (provenance.Stage != GenerationStageKind.ScenePlan)
        {
            throw new ArgumentException(
                "The stored scene plan must have the ScenePlan stage kind.",
                nameof(provenance));
        }

        if (!string.Equals(plan.OutlineHash, current.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The scene plan does not belong to the approved outline.");
        }

        if (plan.Scenes.Count == 0)
        {
            throw new ArgumentException(
                "A scene plan requires at least one scene.", nameof(plan));
        }

        if (!plan.Continuity.SequenceEqual(current.Outline.Continuity))
        {
            throw new InvalidDataException(
                "The scene plan does not carry the outline's continuity.");
        }

        EpisodeOutlineValidator.ValidatePlan(current.Outline, plan, current.Brief);

        cancellationToken.ThrowIfCancellationRequested();

        var planPath = Path.Combine(current.Directory, ScenePlanFileName);
        var markdownPath = Path.Combine(current.Directory, ScenePlanMarkdownFileName);
        var document = new StoredScenePlanDocument(
            OutlineSchemaVersion,
            Path.GetFileName(current.Directory),
            current.OutlineHash,
            plan,
            ToStageDocument(provenance),
            _clock.GetUtcNow());

        await WriteTextAtomicallyAsync(
                markdownPath,
                plan.RenderMarkdown(),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAtomicallyAsync(
                planPath,
                JsonSerializer.Serialize(document, OutlineJsonOptions),
                cancellationToken)
            .ConfigureAwait(false);

        return new StoredEpisodeScenePlan(
            current.Directory,
            planPath,
            markdownPath,
            plan);
    }

    /// <summary>Loads the deterministic scene plan stored with an outline, by id.</summary>
    public async Task<StoredEpisodeScenePlan> LoadScenePlanAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await LoadScenePlanAtAsync(ResolveOutlineDirectory(id), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Loads the scene plan from a directory the store already resolved. Internal
    /// callers hold directories; command input goes through the id overload.
    /// </summary>
    internal async Task<StoredEpisodeScenePlan> LoadScenePlanAtAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        directory = ResolveDraftDirectory(_root, directory, "Outline");
        var path = Path.Combine(directory, ScenePlanFileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException(
                $"Outline '{directory}' has no scene plan; run 'episode plan' first.");
        }

        StoredScenePlanDocument document;
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false);
            document = JsonSerializer.Deserialize<StoredScenePlanDocument>(
                json,
                OutlineJsonOptions)
                ?? throw new InvalidDataException($"Scene plan file '{path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read scene plan file '{path}': {exception.Message}", exception);
        }

        if (document.SchemaVersion != OutlineSchemaVersion
            || string.IsNullOrWhiteSpace(document.Id)
            || document.Plan is null
            || document.Plan.Continuity is null
            || document.Provenance is null
            || string.IsNullOrWhiteSpace(document.OutlineHash))
        {
            throw new InvalidDataException(
                $"Scene plan file '{path}' is incomplete or uses another schema.");
        }

        if (!string.Equals(
            document.Provenance.Stage,
            GenerationStageKind.ScenePlan.ToString(),
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Scene plan file '{path}' has stage '{document.Provenance.Stage}'.");
        }

        EpisodePromptVersions.EnsureAvailable(
            GenerationStageKind.ScenePlan,
            document.Provenance.PromptVersion,
            $"Scene plan '{document.Id}'");

        var outline = await LoadOutlineAtAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(document.OutlineHash, outline.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Scene plan file '{path}' does not belong to the stored outline.");
        }

        if (!document.Plan.Continuity.SequenceEqual(outline.Outline.Continuity))
        {
            throw new InvalidDataException(
                $"Scene plan file '{path}' has stale outline continuity.");
        }

        EpisodeOutlineValidator.ValidatePlan(outline.Outline, document.Plan, outline.Brief);
        return new StoredEpisodeScenePlan(
            directory,
            path,
            Path.Combine(directory, ScenePlanMarkdownFileName),
            document.Plan);
    }

    /// <summary>
    /// Stores one generated scene. The outline is reloaded so approval and content
    /// cannot have changed since the caller loaded it, and the scene must be part
    /// of the stored plan.
    /// </summary>
    public async Task<StoredSceneArtifact> SaveSceneAsync(
        StoredEpisodeOutline outline,
        EpisodeScenePlanEntry scene,
        EpisodeDraft draft,
        GenerationStageProvenance provenance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(provenance);

        var current = await LoadOutlineAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (current.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(current.Directory)}' is "
                + $"{current.Review.Status.ToString().ToLowerInvariant()}; approve it "
                + "before generating scenes.");
        }

        if (!string.Equals(outline.OutlineHash, current.OutlineHash, StringComparison.Ordinal)
            || outline.Review.Status != current.Review.Status)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(current.Directory)}' changed after it was loaded; "
                + "reload it before generating scenes.");
        }

        var plan = await LoadScenePlanAtAsync(current.Directory, cancellationToken)
            .ConfigureAwait(false);
        var planned = plan.Plan.Scenes.FirstOrDefault(item =>
            string.Equals(item.Id, scene.Id, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"Scene '{scene.Id}' is not part of the stored scene plan.");
        if (planned.Number != scene.Number
            || !string.Equals(planned.Objective, scene.Objective, StringComparison.Ordinal)
            || !string.Equals(planned.LocationId, scene.LocationId, StringComparison.Ordinal)
            || planned.TargetWords != scene.TargetWords
            || !planned.CharacterIds.SequenceEqual(scene.CharacterIds)
            || !planned.Props.SequenceEqual(scene.Props)
            || !planned.Beats.SequenceEqual(scene.Beats)
            || !planned.Continuity.SequenceEqual(scene.Continuity))
        {
            throw new InvalidDataException(
                $"Scene '{scene.Id}' does not match the stored scene plan; reload it.");
        }

        if (provenance.Stage != GenerationStageKind.SceneGeneration)
        {
            throw new ArgumentException(
                "A stored scene must have the SceneGeneration stage kind.",
                nameof(provenance));
        }

        EpisodePromptVersions.EnsureAvailable(
            GenerationStageKind.SceneGeneration,
            provenance.PromptVersion,
            $"Scene '{scene.Id}'");
        if (!string.Equals(
            provenance.PromptHash, draft.PromptHash, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The scene provenance must carry the draft's prompt hash.",
                nameof(provenance));
        }

        if (draft.FinishReason != InferencePlatform.Contracts.Models.FinishReason.Stop)
        {
            throw new InvalidDataException(
                $"Scene '{scene.Id}' finished with '{draft.FinishReason}' rather than 'Stop'.");
        }

        var text = draft.Text.Trim();
        if (text.Length == 0)
        {
            throw new InvalidDataException($"Scene '{scene.Id}' is empty.");
        }

        var textPath = Path.Combine(current.Directory, SceneTextPath(scene.Id));
        var metadataPath = Path.Combine(current.Directory, SceneMetadataPath(scene.Id));
        var textHash = ArtifactContentHash.OfText(text);
        var document = new StoredSceneDocument(
            OutlineSchemaVersion,
            Path.GetFileName(current.Directory),
            scene.Id,
            scene.Number,
            current.OutlineHash,
            Path.GetFileName(textPath),
            textHash,
            CountWords(text),
            ToStageDocument(provenance),
            _clock.GetUtcNow());

        await WriteTextAtomicallyAsync(textPath, text, cancellationToken).ConfigureAwait(false);
        await WriteTextAtomicallyAsync(
                metadataPath,
                JsonSerializer.Serialize(document, OutlineJsonOptions),
                cancellationToken)
            .ConfigureAwait(false);

        return new StoredSceneArtifact(
            current.Directory,
            scene.Id,
            scene.Number,
            textPath,
            metadataPath,
            text,
            document.WordCount,
            provenance);
    }

    /// <summary>Loads every generated scene for an outline, in plan order, by id.</summary>
    public async Task<IReadOnlyList<StoredSceneArtifact>> LoadScenesAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await LoadScenesAtAsync(ResolveOutlineDirectory(id), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Loads every generated scene from a directory the store already resolved.</summary>
    internal async Task<IReadOnlyList<StoredSceneArtifact>> LoadScenesAtAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        directory = ResolveDraftDirectory(_root, directory, "Outline");
        var outline = await LoadOutlineAtAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var plan = await LoadScenePlanAtAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var sceneIds = new HashSet<string>(StringComparer.Ordinal);
        var scenes = new List<StoredSceneArtifact>();

        foreach (var path in System.IO.Directory
            .EnumerateFiles(directory, SceneArtifactPrefix + "*.json")
            .Where(path => !string.Equals(
                Path.GetFileName(path), ScenePlanFileName, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal))
        {
            StoredSceneDocument document;
            try
            {
                var json = await File.ReadAllTextAsync(path, cancellationToken)
                    .ConfigureAwait(false);
                document = JsonSerializer.Deserialize<StoredSceneDocument>(
                    json,
                    OutlineJsonOptions)
                    ?? throw new InvalidDataException($"Scene file '{path}' is empty.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"Cannot read scene file '{path}': {exception.Message}", exception);
            }

            if (document.SchemaVersion != OutlineSchemaVersion
                || string.IsNullOrWhiteSpace(document.SceneId)
                || string.IsNullOrWhiteSpace(document.TextFile)
                || string.IsNullOrWhiteSpace(document.TextHash)
                || document.Provenance is null
                || !string.Equals(
                    document.Id,
                    Path.GetFileName(directory),
                    StringComparison.Ordinal)
                || !string.Equals(
                    document.OutlineHash,
                    outline.OutlineHash,
                    StringComparison.Ordinal)
                || !string.Equals(
                    document.TextFile,
                    SceneTextPath(document.SceneId),
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Scene file '{path}' is incomplete, unsafe or stale.");
            }

            var planned = plan.Plan.Scenes.FirstOrDefault(item =>
                string.Equals(item.Id, document.SceneId, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    $"Scene file '{path}' is not part of the stored plan.");
            if (planned.Number != document.Number)
            {
                throw new InvalidDataException(
                    $"Scene '{document.SceneId}' has number {document.Number} but the plan "
                    + $"places it at {planned.Number}.");
            }

            if (!string.Equals(
                document.Provenance.Stage,
                GenerationStageKind.SceneGeneration.ToString(),
                StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Scene file '{path}' has stage '{document.Provenance.Stage}'.");
            }

            if (!string.Equals(
                document.Provenance.FinishReason,
                FinishReason.Stop.ToString(),
                StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Scene '{document.SceneId}' is incomplete: its request finished with "
                    + $"'{document.Provenance.FinishReason}'.");
            }

            EpisodePromptVersions.EnsureAvailable(
                GenerationStageKind.SceneGeneration,
                document.Provenance.PromptVersion,
                $"Scene '{document.SceneId}'");

            if (!sceneIds.Add(document.SceneId))
            {
                throw new InvalidDataException(
                    $"Scene '{document.SceneId}' appears more than once.");
            }

            var textPath = Path.Combine(directory, document.TextFile);
            if (!File.Exists(textPath))
            {
                throw new InvalidDataException(
                    $"Scene '{document.SceneId}' is missing its text file.");
            }

            var text = await File.ReadAllTextAsync(textPath, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(
                ArtifactContentHash.OfText(text), document.TextHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Scene '{document.SceneId}' does not match its content hash.");
            }

            scenes.Add(new StoredSceneArtifact(
                directory,
                document.SceneId,
                document.Number,
                textPath,
                path,
                text,
                document.WordCount,
                FromStageDocument(document.Provenance)));
        }

        return scenes
            .OrderBy(scene => scene.Number)
            .ThenBy(scene => scene.SceneId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Stores the deterministic assembled draft and its findings.</summary>
    public async Task<StoredEpisodeAssembly> SaveAssemblyAsync(
        StoredEpisodeOutline outline,
        EpisodeScenePlan plan,
        EpisodeAssembly assembly,
        GenerationStageProvenance provenance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(provenance);

        var current = await LoadOutlineAtAsync(outline.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (current.Review.Status != OutlineReviewStatus.Approved)
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(current.Directory)}' is not approved.");
        }

        if (!string.Equals(outline.OutlineHash, current.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Outline '{Path.GetFileName(current.Directory)}' changed after it was loaded.");
        }

        var storedPlan = await LoadScenePlanAtAsync(current.Directory, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(storedPlan.Plan.OutlineHash, current.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored scene plan does not match the outline.");
        }

        if (!string.Equals(plan.OutlineHash, current.OutlineHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The scene plan does not belong to the outline.");
        }

        EpisodeOutlineValidator.ValidatePlan(current.Outline, plan, current.Brief);
        if (provenance.Stage != GenerationStageKind.Assembly)
        {
            throw new ArgumentException(
                "A stored assembly must have the Assembly stage kind.", nameof(provenance));
        }

        EpisodePromptVersions.EnsureAvailable(
            GenerationStageKind.Assembly,
            provenance.PromptVersion,
            $"Assembly '{Path.GetFileName(current.Directory)}'");
        if (string.IsNullOrWhiteSpace(assembly.Text)
            || !string.Equals(
                assembly.ContentHash,
                ArtifactContentHash.OfText(assembly.Text),
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("The assembled draft is empty or has a bad hash.");
        }

        if (assembly.SceneIds is null
            || !assembly.SceneIds.SequenceEqual(
                storedPlan.Plan.Scenes.Select(scene => scene.Id)))
        {
            throw new InvalidDataException(
                "The assembled draft does not cover the stored plan in order.");
        }

        var storedScenes = await LoadScenesAtAsync(current.Directory, cancellationToken)
            .ConfigureAwait(false);
        var expectedAssembly = EpisodeAssembler.Assemble(
            current.Brief,
            storedPlan.Plan,
            storedScenes.Select(scene => new EpisodeSceneText(
                    scene.SceneId,
                    scene.Number,
                    scene.Text,
                    scene.Provenance.FinishReason))
                .ToArray());
        if (!string.Equals(assembly.Text, expectedAssembly.Text, StringComparison.Ordinal)
            || !string.Equals(
                assembly.ContentHash,
                expectedAssembly.ContentHash,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The assembled draft is not the persisted scenes in plan order.");
        }

        assembly = expectedAssembly;
        var sceneHashes = storedScenes
            .OrderBy(scene => scene.Number)
            .Select(scene => ArtifactContentHash.OfText(scene.Text.Trim()))
            .ToArray();

        var draftPath = Path.Combine(current.Directory, AssemblyDraftFileName);
        var metadataPath = Path.Combine(current.Directory, AssemblyFileName);
        var document = new StoredAssemblyDocument(
            OutlineSchemaVersion,
            Path.GetFileName(current.Directory),
            current.OutlineHash,
            AssemblyDraftFileName,
            assembly.ContentHash,
            assembly.WordCount,
            assembly.SceneIds,
            sceneHashes,
            assembly.Passed,
            assembly.Findings,
            ToStageDocument(provenance),
            _clock.GetUtcNow());

        await WriteTextAtomicallyAsync(draftPath, assembly.Text, cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAtomicallyAsync(
                metadataPath,
                JsonSerializer.Serialize(document, OutlineJsonOptions),
                cancellationToken)
            .ConfigureAwait(false);

        return new StoredEpisodeAssembly(
            current.Directory, draftPath, metadataPath, assembly, provenance);
    }

    /// <summary>Loads the stored assembly and rejects an unavailable prompt version, by id.</summary>
    public async Task<StoredEpisodeAssembly> LoadAssemblyAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await LoadAssemblyAtAsync(ResolveOutlineDirectory(id), cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Loads the stored assembly from a directory the store already resolved.</summary>
    internal async Task<StoredEpisodeAssembly> LoadAssemblyAtAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        directory = ResolveDraftDirectory(_root, directory, "Outline");
        var outline = await LoadOutlineAtAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var plan = await LoadScenePlanAtAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var scenes = await LoadScenesAtAsync(directory, cancellationToken)
            .ConfigureAwait(false);
        var metadataPath = Path.Combine(directory, AssemblyFileName);
        if (!File.Exists(metadataPath))
        {
            throw new InvalidDataException(
                $"Outline '{directory}' has no assembly; run 'episode assemble' first.");
        }

        StoredAssemblyDocument document;
        try
        {
            var json = await File.ReadAllTextAsync(metadataPath, cancellationToken)
                .ConfigureAwait(false);
            document = JsonSerializer.Deserialize<StoredAssemblyDocument>(
                json,
                OutlineJsonOptions)
                ?? throw new InvalidDataException(
                    $"Assembly file '{metadataPath}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read assembly file '{metadataPath}': {exception.Message}", exception);
        }

        if (document.SchemaVersion != OutlineSchemaVersion
            || string.IsNullOrWhiteSpace(document.DraftFile)
            || string.IsNullOrWhiteSpace(document.ContentHash)
            || document.Provenance is null
            || document.Findings is null
            || document.Findings.Any(finding => finding is null)
            || document.SceneIds is null
            || document.SceneHashes is null
            || !string.Equals(
                document.DraftFile, AssemblyDraftFileName, StringComparison.Ordinal)
            || !string.Equals(
                document.Id, Path.GetFileName(directory), StringComparison.Ordinal)
            || !string.Equals(
                document.OutlineHash, outline.OutlineHash, StringComparison.Ordinal)
            || !document.SceneIds.SequenceEqual(
                plan.Plan.Scenes.Select(scene => scene.Id)))
        {
            throw new InvalidDataException(
                $"Assembly file '{metadataPath}' is incomplete, stale or from another outline.");
        }

        if (!string.Equals(
            document.Provenance.Stage,
            GenerationStageKind.Assembly.ToString(),
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Assembly file '{metadataPath}' has stage '{document.Provenance.Stage}'.");
        }

        EpisodePromptVersions.EnsureAvailable(
            GenerationStageKind.Assembly,
            document.Provenance.PromptVersion,
            $"Assembly '{Path.GetFileName(directory)}'");

        var textPath = Path.Combine(directory, document.DraftFile);
        if (!File.Exists(textPath))
        {
            throw new InvalidDataException(
                $"Assembly '{Path.GetFileName(directory)}' is missing its draft file.");
        }

        if (scenes.Count != plan.Plan.Scenes.Count
            || scenes.Any(scene => !plan.Plan.Scenes.Any(
                planned => string.Equals(planned.Id, scene.SceneId, StringComparison.Ordinal))))
        {
            throw new InvalidDataException(
                $"Assembly '{Path.GetFileName(directory)}' has incomplete or extra source scenes.");
        }

        var text = await File.ReadAllTextAsync(textPath, cancellationToken)
            .ConfigureAwait(false);
        var byId = scenes.ToDictionary(scene => scene.SceneId, StringComparer.Ordinal);
        var expectedHashes = plan.Plan.Scenes
            .Select(scene => ArtifactContentHash.OfText(byId[scene.Id].Text.Trim()))
            .ToArray();
        var expected = EpisodeAssembler.Assemble(
            outline.Brief,
            plan.Plan,
            scenes.Select(scene => new EpisodeSceneText(
                    scene.SceneId,
                    scene.Number,
                    scene.Text,
                    scene.Provenance.FinishReason))
                .ToArray());
        if (!string.Equals(text, expected.Text, StringComparison.Ordinal)
            || !string.Equals(document.ContentHash, expected.ContentHash, StringComparison.Ordinal)
            || document.WordCount != expected.WordCount
            || !document.SceneHashes.SequenceEqual(expectedHashes)
            || !document.Findings.SequenceEqual(expected.Findings)
            || document.Passed != expected.Passed)
        {
            throw new InvalidDataException(
                $"Assembly '{Path.GetFileName(directory)}' does not match its source scenes.");
        }

        var assembly = expected;
        return new StoredEpisodeAssembly(
            directory,
            textPath,
            metadataPath,
            assembly,
            FromStageDocument(document.Provenance));
    }

    private async Task<StoredOutlineDocument> ReadOutlineDocumentAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, OutlineStageFileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException(
                $"No outline exists at '{directory}'.");
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false);
            var document = JsonSerializer.Deserialize<StoredOutlineDocument>(
                json,
                OutlineJsonOptions);
            if (document is null)
            {
                throw new InvalidDataException(
                    $"Outline file '{path}' is empty.");
            }

            if (document.SchemaVersion != OutlineSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Outline file '{path}' uses schema {document.SchemaVersion}; "
                    + $"this build reads {OutlineSchemaVersion}.");
            }

            if (string.IsNullOrWhiteSpace(document.Id)
                || document.Brief is null
                || document.Outline is null
                || document.Review is null
                || document.Provenance is null
                || document.AllowedCharacterIds is null
                || document.AllowedLocationIds is null
                || document.AllowedProps is null
                || string.IsNullOrWhiteSpace(document.OutlineHash))
            {
                throw new InvalidDataException(
                    $"Outline file '{path}' is incomplete.");
            }

            ValidateOutlineShape(document, path);

            var expectedHash = ArtifactContentHash.OfText(
                document.Outline.RenderMarkdown());
            if (!string.Equals(
                document.OutlineHash,
                expectedHash,
                StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Outline file '{path}' does not match its content hash.");
            }

            return document;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read outline file '{path}': {exception.Message}",
                exception);
        }
    }

    private static void ValidateOutlineShape(
        StoredOutlineDocument document,
        string path)
    {
        if (!Enum.IsDefined(document.Review.Status)
            || !string.Equals(
                document.Provenance.Stage,
                GenerationStageKind.Outline.ToString(),
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Outline file '{path}' has an invalid review or stage state.");
        }

        EpisodePromptVersions.EnsureAvailable(
            GenerationStageKind.Outline,
            document.Provenance.PromptVersion,
            "Outline");

        if (document.Review.Status != OutlineReviewStatus.Draft
            && (document.Review.Approver is null || document.Review.DecidedAt is null))
        {
            throw new InvalidDataException(
                $"Outline file '{path}' has a decision without an approver or timestamp.");
        }

        if (document.Brief.Cast is null
            || document.Brief.Constraints is null
            || document.Brief.BannedTerms is null
            || document.Brief.RequiredMentions is null)
        {
            throw new InvalidDataException(
                $"Outline file '{path}' has null collections.");
        }

        if (document.Brief.Cast.Any(item => item is null))
        {
            throw new InvalidDataException(
                $"Outline file '{path}' has a null cast entry.");
        }

        EpisodeOutlineValidator.ValidateStructure(document.Outline);
    }

    private static async Task WriteOutlineDocumentAsync(
        string directory,
        StoredOutlineDocument document,
        CancellationToken cancellationToken)
    {
        await WriteTextAtomicallyAsync(
                Path.Combine(directory, OutlineStageFileName),
                JsonSerializer.Serialize(document, OutlineJsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteTextAtomicallyAsync(
        string path,
        string text,
        CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await WriteOwnerOnlyTextAsync(temporary, text, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }

    private string ResolveOutlineDirectory(string id)
    {
        var candidate = ResolveDraftId(_root, id, "Outline");

        if (File.Exists(Path.Combine(candidate, OutlineStageFileName)))
        {
            return candidate;
        }

        if (System.IO.Directory.Exists(_root))
        {
            foreach (var directory in System.IO.Directory.EnumerateDirectories(_root))
            {
                if (string.Equals(
                    Path.GetFileName(directory),
                    id,
                    StringComparison.OrdinalIgnoreCase)
                    && !IsLink(directory)
                    && File.Exists(Path.Combine(directory, OutlineStageFileName)))
                {
                    return directory;
                }
            }
        }

        throw new InvalidDataException(
            $"Outline '{id}' was not found under '{_root}'.");
    }

    private static bool IsLink(string directory) =>
        (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;

    private static string SceneTextPath(string sceneId) =>
        SceneArtifactPrefix + sceneId + ".md";

    private static string SceneMetadataPath(string sceneId) =>
        SceneArtifactPrefix + sceneId + ".json";

    private static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static GenerationStageProvenance FromStageDocument(StoredStageDocument stage)
    {
        if (!Enum.TryParse<GenerationStageKind>(stage.Stage, out var kind)
            || !Enum.TryParse<InferencePlatform.Contracts.Models.FinishReason>(
                stage.FinishReason, out var finishReason))
        {
            throw new InvalidDataException(
                $"Stored stage '{stage.Stage}' or finish reason '{stage.FinishReason}' is invalid.");
        }

        return new GenerationStageProvenance
        {
            Stage = kind,
            PromptVersion = stage.PromptVersion,
            PromptHash = stage.PromptHash,
            RequestId = stage.RequestId,
            ProviderId = stage.ProviderId,
            ModelId = stage.ModelId,
            FinishReason = finishReason,
            Usage = stage.Usage is null
                ? null
                : new InferencePlatform.Contracts.Models.TokenUsage
                {
                    PromptTokens = stage.Usage.PromptTokens,
                    CompletionTokens = stage.Usage.CompletionTokens,
                    TotalTokens = stage.Usage.TotalTokens,
                },
            RequestedProviderId = stage.RequestedProviderId,
            RequestedModelId = stage.RequestedModelId,
            RequestedMaxTokens = stage.RequestedMaxTokens,
            Temperature = stage.Temperature,
            Seed = stage.Seed,
            DurationMs = stage.Timing?.DurationMs,
            FirstTokenMs = stage.Timing?.FirstTokenMs,
            ProviderVersion = stage.Engine?.ProviderVersion,
            Backend = stage.Engine?.Backend,
            Device = stage.Engine?.Device,
            CreatedAt = stage.CreatedAt,
            ArtifactTypes = stage.ArtifactTypes ?? Array.Empty<string>(),
        };
    }

    private static StoredBriefDocument ToBriefDocument(EpisodeBrief brief) => new(
        brief.Title,
        brief.Premise,
        brief.Tone,
        brief.Length is null
            ? null
            : new StoredLengthDocument(
                brief.Length.TargetMinutes,
                brief.Length.TargetWords),
        brief.Cast
            .Select(member => new StoredCastDocument(
                member.Name,
                member.Role,
                member.Description))
            .ToArray(),
        brief.Constraints.ToArray(),
        brief.BannedTerms.ToArray(),
        brief.RequiredMentions.ToArray(),
        brief.MaxScenes);

    private static EpisodeBrief FromBriefDocument(StoredBriefDocument brief) =>
        EpisodeBrief.Create(
            brief.Title,
            brief.Premise,
            brief.Tone,
            brief.Length is null
                ? null
                : new EpisodeLength(
                    brief.Length.TargetMinutes,
                    brief.Length.TargetWords),
            brief.Constraints,
            brief.Cast.Select(member => CastMember.Create(
                member.Name,
                member.Role,
                member.Description)),
            brief.BannedTerms,
            brief.RequiredMentions,
            brief.MaxScenes);

    private sealed record StoredOutlineDocument(
        int SchemaVersion,
        string Id,
        DateTimeOffset CreatedAt,
        string? ProjectId,
        string? EpisodeId,
        StoredBriefDocument Brief,
        EpisodeOutline Outline,
        OutlineReview Review,
        StoredStageDocument Provenance,
        IReadOnlyList<string> AllowedCharacterIds,
        IReadOnlyList<string> AllowedLocationIds,
        IReadOnlyList<string> AllowedProps,
        string OutlineHash);

    private sealed record StoredScenePlanDocument(
        int SchemaVersion,
        string Id,
        string OutlineHash,
        EpisodeScenePlan Plan,
        StoredStageDocument Provenance,
        DateTimeOffset CreatedAt);

    private sealed record StoredSceneDocument(
        int SchemaVersion,
        string Id,
        string SceneId,
        int Number,
        string OutlineHash,
        string TextFile,
        string TextHash,
        int WordCount,
        StoredStageDocument Provenance,
        DateTimeOffset CreatedAt);

    private sealed record StoredAssemblyDocument(
        int SchemaVersion,
        string Id,
        string OutlineHash,
        string DraftFile,
        string ContentHash,
        int WordCount,
        IReadOnlyList<string> SceneIds,
        IReadOnlyList<string> SceneHashes,
        bool Passed,
        IReadOnlyList<EpisodeAssemblyFinding> Findings,
        StoredStageDocument Provenance,
        DateTimeOffset CreatedAt);
}
