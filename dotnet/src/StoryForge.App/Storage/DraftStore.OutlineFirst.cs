using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App.Storage;

public sealed partial class DraftStore
{
    private const string OutlineStageFileName = "outline.json";
    private const string OutlineMarkdownFileName = "outline.md";
    private const string ScenePlanFileName = "scene-plan.json";
    private const string ScenePlanMarkdownFileName = "scene-plan.md";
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
        System.IO.Directory.CreateDirectory(staging);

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

            await File.WriteAllTextAsync(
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

    /// <summary>Loads a stored outline by directory name or path.</summary>
    /// <exception cref="InvalidDataException">The outline is missing or unreadable.</exception>
    public async Task<StoredEpisodeOutline> LoadOutlineAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var directory = ResolveOutlineDirectory(id);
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
                $"Outline '{id}' contains an unusable brief: {exception.Message}",
                exception);
        }

        if (document.Outline.Scenes.Count == 0)
        {
            throw new InvalidDataException($"Outline '{id}' has no scenes.");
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
        return await LoadOutlineAsync(directory, cancellationToken).ConfigureAwait(false);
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
        return await LoadOutlineAsync(directory, cancellationToken).ConfigureAwait(false);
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

        var current = await LoadOutlineAsync(outline.Directory, cancellationToken)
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
            await File.WriteAllTextAsync(temporary, text, cancellationToken)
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
        var candidate = Path.IsPathRooted(id)
            ? Path.GetFullPath(id)
            : Path.Combine(_root, id);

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
                    && File.Exists(Path.Combine(directory, OutlineStageFileName)))
                {
                    return directory;
                }
            }
        }

        throw new InvalidDataException(
            $"Outline '{id}' was not found under '{_root}'.");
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
}
