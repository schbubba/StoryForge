using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Tools;

namespace StoryForge.App;

/// <summary>Lists registered tools and runs one against a stored artifact.</summary>
public sealed class ToolCommand
{
    private readonly StoryToolCatalog _catalog;
    private readonly StoryToolRunner _runner;
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly ProjectArtifactContentReader _content;
    private readonly TimeProvider _clock;

    public ToolCommand(
        StoryToolCatalog catalog,
        StoryToolRunner runner,
        ProjectWorkspaceResolver workspaces,
        ProjectArtifactContentReader content,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(clock);

        _catalog = catalog;
        _runner = runner;
        _workspaces = workspaces;
        _content = content;
        _clock = clock;
    }

    public async Task<int> ExecuteAsync(
        ToolCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (arguments.Action == ToolAction.Help)
        {
            if (arguments.Error is not null)
            {
                await error.WriteLineAsync(arguments.Error).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(
                    "Use 'tool list' or 'tool run --project <slug> --artifact <id> "
                    + "--version <n> [--tool <id>] [--projects <dir>]'.")
                .ConfigureAwait(false);
            return 0;
        }

        if (arguments.Action == ToolAction.List)
        {
            foreach (var tool in _catalog.Tools)
            {
                await output.WriteLineAsync(
                        $"{tool.Descriptor.Id} {tool.Descriptor.Version} "
                        + $"[{string.Join(',', tool.Descriptor.Capabilities)}] "
                        + tool.Descriptor.Description)
                    .ConfigureAwait(false);
            }

            return 0;
        }

        var workspace = await _workspaces
            .ResolveAsync(
                arguments.ProjectId!,
                episodeId: null,
                forWriting: false,
                cancellationToken)
            .ConfigureAwait(false);
        var graph = await new ArtifactGraphRepository(new ProjectDatabase(workspace.Project.Directory))
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var reference = new ArtifactRef(arguments.ArtifactId!, arguments.Version!.Value);
        if (!graph.TryGetNode(reference, out var node) || node is null)
        {
            throw new InvalidDataException(
                $"Project '{workspace.Project.Project.Id}' has no artifact '{reference}'.");
        }

        var artifact = await _content
            .ReadAsync(workspace.Project.Directory, node, cancellationToken)
            .ConfigureAwait(false);
        var input = new StoryToolInput
        {
            ArtifactId = node.Ref.ArtifactId,
            Version = node.Ref.Version,
            ArtifactType = node.ArtifactType,
            ContentHash = node.ContentHash
                ?? throw new InvalidDataException(
                    $"Artifact '{node.Ref}' has no content hash."),
        };
        var runner = new ProjectToolRunner(
            _catalog, _runner, workspace.Project.Directory, _clock);
        var outcome = await runner
            .RunAsync(
                arguments.ToolId!, input, artifact.Text, node.EpisodeId, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync(
                $"tool={outcome.ToolId} status={outcome.Status} "
                + $"result={outcome.ResultRef?.ToString() ?? "unrecorded"} "
                + $"file={outcome.ResultPath ?? "none"} "
                + $"media={outcome.MediaRefs?.Count ?? 0}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(outcome.Summary).ConfigureAwait(false);
        if (outcome.Error is not null)
        {
            await error.WriteLineAsync(outcome.Error).ConfigureAwait(false);
        }

        return outcome.Status == StoryToolStatus.Succeeded && outcome.Error is null ? 0 : 1;
    }
}
