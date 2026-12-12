using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>The durable outcome of one media generation, including storage failure.</summary>
public sealed record MediaRunOutcome(
    string Status,
    string Summary,
    MediaResultRecord Result,
    string? ResultPath = null,
    IReadOnlyList<ArtifactRef>? AssetRefs = null,
    string? Error = null);

/// <summary>
/// Orchestrates one media generation: the request goes to the Python inference
/// service, the returned bytes are stored under the project's <c>media/</c>
/// directory and each asset becomes a linked graph node. No engine or media
/// decision runs here.
/// </summary>
public sealed class ProjectMediaRunner
{
    private readonly IInferenceServiceClient _client;
    private readonly MediaArtifactStore _store;
    private readonly string _projectDirectory;
    private readonly TimeProvider _clock;
    private readonly IArtifactGraphStore? _artifacts;

    public ProjectMediaRunner(
        IInferenceServiceClient client,
        string projectDirectory,
        TimeProvider clock,
        IArtifactGraphStore? artifacts = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(clock);

        _client = client;
        _projectDirectory = projectDirectory;
        _clock = clock;
        _store = new MediaArtifactStore(clock);
        _artifacts = artifacts;
    }

    public async Task<MediaRunOutcome> RunAsync(
        MediaGenerationRequest request,
        string? episodeId,
        CancellationToken cancellationToken = default)
    {
        Validate(request);

        MediaGenerationResult generated;
        try
        {
            generated = await _client
                .GenerateMediaAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InferenceServiceException exception)
        {
            return await FailureAsync(
                    request,
                    exception.Error?.Code ?? "media_generation_failed",
                    exception.Error?.Message ?? exception.Message,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            return await FailureAsync(
                    request, "media_service_unavailable", exception.Message, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return await FailureAsync(
                    request, "media_service_failed", exception.Message, cancellationToken)
                .ConfigureAwait(false);
        }

        if (generated.Status is not MediaGenerationStatus.Succeeded
            || generated.Artifacts.Count == 0)
        {
            return await FailureAsync(
                    request,
                    "media_output_invalid",
                    "The media service returned no media artifacts.",
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (generated.Artifacts
            .Select(artifact => artifact.ArtifactType)
            .Distinct(StringComparer.Ordinal)
            .Count() != generated.Artifacts.Count)
        {
            return await FailureAsync(
                    request,
                    "media_output_invalid",
                    "The media service returned more than one artifact of the same type.",
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var stored = new List<MediaAssetRecord>();
        try
        {
            foreach (var artifact in generated.Artifacts)
            {
                if (!ArtifactTypes.IsMedia(artifact.ArtifactType))
                {
                    throw new InvalidDataException(
                        $"The media service returned '{artifact.ArtifactType}', "
                        + "which is not an image, audio or video artifact.");
                }

                var write = await _store
                    .WriteAssetAsync(_projectDirectory, artifact, cancellationToken)
                    .ConfigureAwait(false);
                stored.Add(write.Asset);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Nothing refers to these files yet, so a failed attempt leaves none.
            CleanupStored(stored);
            return await FailureAsync(
                    request, "media_storage_failed", exception.Message, cancellationToken)
                .ConfigureAwait(false);
        }

        var record = Success(request, generated, stored);
        var summary = Summary(record);
        StoredMediaResult saved;
        try
        {
            saved = await _store
                .WriteResultAsync(_projectDirectory, record, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Without the result record the stored files are unreferenced.
            CleanupStored(stored);
            return new MediaRunOutcome(
                MediaResultStatus.Succeeded,
                summary,
                record,
                Error: $"Media result storage failed: {exception.Message}");
        }

        try
        {
            var references = await RecordAsync(
                    new ProjectDatabase(_projectDirectory),
                    request,
                    episodeId,
                    stored,
                    cancellationToken)
                .ConfigureAwait(false);
            return new MediaRunOutcome(
                MediaResultStatus.Succeeded, summary, record, saved.Path, references);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new MediaRunOutcome(
                MediaResultStatus.Succeeded,
                summary,
                record,
                saved.Path,
                Error: $"Media was stored but graph recording failed: {exception.Message}");
        }
    }

    private void CleanupStored(IEnumerable<MediaAssetRecord> assets)
    {
        foreach (var asset in assets)
        {
            MediaArtifactStore.DeleteAsset(_projectDirectory, asset.MediaId);
        }
    }

    private async Task<MediaRunOutcome> FailureAsync(
        MediaGenerationRequest request,
        string code,
        string message,
        CancellationToken cancellationToken)
    {
        var record = Failure(request, code, message);
        var summary = Summary(record);
        try
        {
            var saved = await _store
                .WriteResultAsync(_projectDirectory, record, cancellationToken)
                .ConfigureAwait(false);
            return new MediaRunOutcome(MediaResultStatus.Failed, summary, record, saved.Path);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new MediaRunOutcome(
                MediaResultStatus.Failed,
                summary,
                record,
                Error: $"Media result storage failed: {exception.Message} ({message})");
        }
    }

    private MediaResultRecord Success(
        MediaGenerationRequest request,
        MediaGenerationResult generated,
        IReadOnlyList<MediaAssetRecord> stored)
    {
        var provenance = generated.Provenance;
        return new MediaResultRecord
        {
            Status = MediaResultStatus.Succeeded,
            Modality = ModalityValue(generated.Modality),
            RequestId = generated.RequestId,
            Assets = stored,
            Provenance = new MediaProvenanceRecord
            {
                EngineId = provenance.EngineId,
                EngineVersion = provenance.EngineVersion,
                ModelId = provenance.ModelId,
                Licence = provenance.Licence,
                Attribution = provenance.Attribution,
                Execution = ExecutionValue(provenance.Execution),
                Seed = provenance.Seed,
                Parameters = new Dictionary<string, string>(
                    provenance.Parameters, StringComparer.Ordinal),
                Inputs = provenance.Inputs.Select(Input).ToArray(),
                StartedAt = provenance.StartedAt,
                CompletedAt = provenance.CompletedAt,
            },
            CreatedAt = generated.CreatedAt,
            ContractVersion = generated.ContractVersion,
        };
    }

    private MediaResultRecord Failure(
        MediaGenerationRequest request,
        string code,
        string message)
    {
        var now = _clock.GetUtcNow();
        return new MediaResultRecord
        {
            Status = MediaResultStatus.Failed,
            Modality = ModalityValue(request.Modality),
            RequestId = $"media-failed-{Guid.NewGuid():N}",
            Assets = Array.Empty<MediaAssetRecord>(),
            Provenance = new MediaProvenanceRecord
            {
                EngineId = request.Engine ?? "unresolved",
                EngineVersion = "unknown",
                ModelId = "unknown",
                Licence = "n/a",
                Execution = "unknown",
                Seed = request.Seed,
                Parameters = new Dictionary<string, string>(
                    request.Parameters, StringComparer.Ordinal),
                Inputs = request.Inputs.Select(Input).ToArray(),
                StartedAt = now,
                CompletedAt = now,
            },
            Error = new MediaFailureRecord(code, message),
            CreatedAt = now,
            ContractVersion = "1.0.0",
        };
    }

    private static MediaInputRecord Input(MediaGenerationInput input) => new(
        input.ArtifactId, input.Version, input.ArtifactType, input.ContentHash);

    private async Task<IReadOnlyList<ArtifactRef>> RecordAsync(
        ProjectDatabase database,
        MediaGenerationRequest request,
        string? episodeId,
        IReadOnlyList<MediaAssetRecord> assets,
        CancellationToken cancellationToken)
    {
        var repository = _artifacts
            ?? new ArtifactGraphRepository(database);
        var projectId = await ReadProjectIdAsync(database, cancellationToken)
            .ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var references = new List<ArtifactRef>();

            foreach (var asset in assets)
            {
                var family = DraftArtifactFamily.For(episodeId, asset.ArtifactType);
                var head = graph.Versions(family).LastOrDefault();
                var reference = new ArtifactRef(family, (head?.Ref.Version ?? 0) + 1);
                graph.AddNode(ArtifactNode.Create(
                    projectId,
                    reference,
                    asset.ArtifactType,
                    ArtifactStatus.Draft,
                    _clock.GetUtcNow(),
                    episodeId,
                    asset.MediaId,
                    asset.ContentHash));

                foreach (var input in request.Inputs)
                {
                    var inputRef = new ArtifactRef(input.ArtifactId, input.Version);
                    if (graph.TryGetNode(inputRef, out _))
                    {
                        graph.AddEdge(ArtifactEdge.Create(
                            projectId, reference, inputRef, ArtifactEdgeRole.Primary));
                    }
                }

                if (head is not null)
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        projectId, reference, head.Ref, ArtifactEdgeRole.Primary));
                }

                references.Add(reference);
            }

            try
            {
                await repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return references;
            }
            catch (ArtifactGraphConflictException) when (attempt < 3)
            {
                // Another writer added a node. Reload and choose the next version.
            }
        }
    }

    private static async Task<string> ReadProjectIdAsync(
        ProjectDatabase database,
        CancellationToken cancellationToken)
    {
        await using var connection = await database
            .OpenAsync(create: false, readOnly: true, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        return project.Id;
    }

    private static string Summary(MediaResultRecord record) =>
        record.Error is null
            ? $"{record.Provenance.EngineId} generated {record.Assets.Count} "
                + $"{record.Modality} asset(s)."
            : $"Media generation failed: {record.Error.Message}";

    private static string ModalityValue(MediaModality modality) => modality switch
    {
        MediaModality.Image => "image",
        MediaModality.Speech => "speech",
        MediaModality.Music => "music",
        MediaModality.SoundEffect => "sound_effect",
        MediaModality.Video => "video",
        _ => throw new ArgumentOutOfRangeException(nameof(modality), modality, null),
    };

    private static string ExecutionValue(MediaExecution execution) =>
        execution is MediaExecution.Hosted ? "hosted" : "local";

    private static void Validate(MediaGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);
        if (request.Inputs is null || request.Inputs.Count == 0)
        {
            throw new ArgumentException(
                "A media request needs at least one input artifact.", nameof(request));
        }

        foreach (var input in request.Inputs)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input.ArtifactId, nameof(request));
            ArgumentException.ThrowIfNullOrWhiteSpace(input.ArtifactType, nameof(request));
            if (input.Version < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request), "A media input version must be at least one.");
            }

            if (input.ContentHash is not { Length: 64 })
            {
                throw new ArgumentException(
                    "A media input content hash must be a lowercase SHA-256 hex digest.",
                    nameof(request));
            }
        }

        if (request.Parameters is null)
        {
            throw new ArgumentException(
                "Media parameters must not be null.", nameof(request));
        }
    }
}
