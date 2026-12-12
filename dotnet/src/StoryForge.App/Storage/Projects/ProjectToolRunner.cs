using System.Text.Json;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Story;
using StoryForge.ShortDrama.Tools;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>The durable outcome of one tool invocation, including storage failure.</summary>
public sealed record ToolRunOutcome(
    string ToolId,
    string Status,
    string Summary,
    StoryToolResult Result,
    string? ResultPath = null,
    ArtifactRef? ResultRef = null,
    IReadOnlyList<ArtifactRef>? MediaRefs = null,
    string? Error = null);

/// <summary>
/// Runs one registered tool against project canon, stores its result under the
/// project's <c>tools/</c> directory and records linked graph nodes. Media files
/// are stored under <c>media/</c>. Tool, media and graph failures are returned as
/// outcomes; they do not escape into the caller's draft or episode pipeline.
/// </summary>
public sealed class ProjectToolRunner
{
    private static readonly JsonElement EmptyOutput = JsonDocument
        .Parse("{}")
        .RootElement
        .Clone();

    private readonly StoryToolCatalog _catalog;
    private readonly StoryToolRunner _runner;
    private readonly ToolResultStore _store;
    private readonly MediaStore _media;
    private readonly string _projectDirectory;
    private readonly TimeProvider _clock;

    public ProjectToolRunner(
        StoryToolCatalog catalog,
        StoryToolRunner runner,
        string projectDirectory,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(clock);

        _catalog = catalog;
        _runner = runner;
        _projectDirectory = projectDirectory;
        _clock = clock;
        _store = new ToolResultStore(clock);
        _media = new MediaStore(clock);
    }

    public async Task<ToolRunOutcome> RunAsync(
        string toolId,
        StoryToolInput input,
        string text,
        string? episodeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(text);

        var tool = _catalog.Get(toolId);
        var database = new ProjectDatabase(_projectDirectory);
        StoryToolRun run;
        try
        {
            var bible = await ReadBibleAsync(database, cancellationToken).ConfigureAwait(false);
            var request = new StoryToolRequest
            {
                ProjectId = await ReadProjectIdAsync(database, cancellationToken)
                    .ConfigureAwait(false),
                EpisodeId = episodeId,
                Inputs = new[] { input },
                Text = text,
                Bible = bible,
            };
            run = await _runner
                .RunAsync(tool, request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            run = new StoryToolRun(
                Failure(
                    tool.Descriptor,
                    input,
                    $"Tool '{toolId}' could not read its project inputs: {exception.Message}"),
                Array.Empty<StoryToolArtifact>());
        }

        var result = run.Result;
        StoredToolResult stored;
        try
        {
            stored = await _store
                .WriteAsync(_projectDirectory, result, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new ToolRunOutcome(
                toolId,
                result.Status,
                result.Summary,
                result,
                Error: $"Result storage failed: {exception.Message}");
        }

        var media = new List<StoredMediaArtifact>();
        string? mediaError = null;
        foreach (var artifact in run.Artifacts)
        {
            try
            {
                media.Add(await _media
                        .WriteAsync(_projectDirectory, artifact, cancellationToken)
                        .ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                mediaError = $"Media storage failed: {exception.Message}";
            }
        }

        try
        {
            var record = await RecordAsync(
                    database,
                    input,
                    episodeId,
                    stored,
                    media,
                    cancellationToken)
                .ConfigureAwait(false);
            return new ToolRunOutcome(
                toolId,
                result.Status,
                result.Summary,
                result,
                stored.Path,
                record.Result,
                record.Media,
                mediaError);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new ToolRunOutcome(
                toolId,
                result.Status,
                result.Summary,
                result,
                stored.Path,
                Error: mediaError
                    ?? $"Result was stored but graph recording failed: {exception.Message}");
        }
    }

    private async Task<ToolGraphRecord> RecordAsync(
        ProjectDatabase database,
        StoryToolInput input,
        string? episodeId,
        StoredToolResult stored,
        IReadOnlyList<StoredMediaArtifact> media,
        CancellationToken cancellationToken)
    {
        var repository = new ArtifactGraphRepository(database);
        var projectId = await ReadProjectIdAsync(database, cancellationToken)
            .ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var family = DraftArtifactFamily.For(episodeId, ArtifactTypes.ToolResult);
            var head = graph.Versions(family).LastOrDefault();
            var reference = new ArtifactRef(family, (head?.Ref.Version ?? 0) + 1);
            var node = ArtifactNode.Create(
                projectId,
                reference,
                ArtifactTypes.ToolResult,
                ArtifactStatus.Draft,
                _clock.GetUtcNow(),
                episodeId,
                stored.ResultId,
                stored.ContentHash);
            graph.AddNode(node);

            var inputRef = new ArtifactRef(input.ArtifactId, input.Version);
            if (graph.TryGetNode(inputRef, out _))
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, reference, inputRef, ArtifactEdgeRole.Primary));
            }

            if (head is not null)
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, reference, head.Ref, ArtifactEdgeRole.Primary));
            }

            var mediaRefs = new List<ArtifactRef>();
            foreach (var item in media)
            {
                var mediaFamily = DraftArtifactFamily.For(
                    episodeId, item.Artifact.ArtifactType);
                var mediaHead = graph.Versions(mediaFamily).LastOrDefault();
                var mediaRef = new ArtifactRef(
                    mediaFamily, (mediaHead?.Ref.Version ?? 0) + 1);
                graph.AddNode(ArtifactNode.Create(
                    projectId,
                    mediaRef,
                    item.Artifact.ArtifactType,
                    ArtifactStatus.Draft,
                    _clock.GetUtcNow(),
                    episodeId,
                    item.MediaId,
                    item.ContentHash));
                if (graph.TryGetNode(inputRef, out _))
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        projectId, mediaRef, inputRef, ArtifactEdgeRole.Primary));
                }

                graph.AddEdge(ArtifactEdge.Create(
                    projectId, mediaRef, reference, ArtifactEdgeRole.Context));
                mediaRefs.Add(mediaRef);
            }

            try
            {
                await repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return new ToolGraphRecord(reference, mediaRefs);
            }
            catch (ArtifactGraphConflictException) when (attempt < 3)
            {
                // Another writer added a node. Reload and choose the next version.
            }
        }
    }

    private static async Task<StoryBible> ReadBibleAsync(
        ProjectDatabase database,
        CancellationToken cancellationToken)
    {
        await using var connection = await database
            .OpenAsync(create: false, readOnly: true, cancellationToken)
            .ConfigureAwait(false);
        return await database
            .ReadStoryBibleAsync(connection, cancellationToken)
            .ConfigureAwait(false);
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

    private StoryToolResult Failure(
        StoryToolDescriptor descriptor,
        StoryToolInput input,
        string message)
    {
        var now = _clock.GetUtcNow();
        var result = new StoryToolResult
        {
            Status = StoryToolStatus.Failed,
            Summary = $"Tool '{descriptor.Id}' failed.",
            Output = EmptyOutput,
            Provenance = new StoryToolProvenance
            {
                ToolId = descriptor.Id,
                ToolVersion = descriptor.Version,
                StartedAt = now,
                CompletedAt = now,
                Inputs = new[] { input },
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal),
            },
            Error = new StoryToolError
            {
                Code = "tool_input_failed",
                Message = message,
            },
        };
        result.Validate();
        return result;
    }

    private sealed record ToolGraphRecord(
        ArtifactRef Result,
        IReadOnlyList<ArtifactRef> Media);
}
