using System.Text.Json;

namespace StoryForge.ShortDrama.Tools;

/// <summary>
/// Runs one tool and turns every non-cancellation failure into a stored-result
/// value. Callers can persist the failure without losing the draft or episode
/// pipeline that invoked the tool.
/// </summary>
public sealed class StoryToolRunner
{
    private static readonly JsonElement EmptyOutput = JsonDocument
        .Parse("{}")
        .RootElement
        .Clone();

    private readonly TimeProvider _clock;

    public StoryToolRunner(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    public async Task<StoryToolRun> RunAsync(
        IStoryTool tool,
        StoryToolRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        var descriptor = tool.Descriptor;
        var startedAt = _clock.GetUtcNow();
        try
        {
            var output = await tool
                .RunAsync(request, cancellationToken)
                .ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentException.ThrowIfNullOrWhiteSpace(output.Summary);
            ArgumentNullException.ThrowIfNull(output.ResultJson);
            var artifacts = output.Artifacts ?? Array.Empty<StoryToolArtifact>();
            foreach (var artifact in artifacts)
            {
                artifact.Validate();
            }

            using var document = JsonDocument.Parse(output.ResultJson);
            var result = new StoryToolResult
            {
                Status = StoryToolStatus.Succeeded,
                Summary = output.Summary,
                Output = document.RootElement.Clone(),
                Provenance = Provenance(descriptor, request, startedAt),
            };
            result.Validate();
            return new StoryToolRun(result, artifacts.ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var result = new StoryToolResult
            {
                Status = StoryToolStatus.Failed,
                Summary = $"Tool '{descriptor.Id}' failed.",
                Output = EmptyOutput,
                Provenance = Provenance(descriptor, request, startedAt),
                Error = new StoryToolError
                {
                    Code = "tool_failed",
                    Message = $"{exception.GetType().Name}: {Bound(exception.Message)}",
                },
            };
            result.Validate();
            return new StoryToolRun(result, Array.Empty<StoryToolArtifact>());
        }
    }

    private StoryToolProvenance Provenance(
        StoryToolDescriptor descriptor,
        StoryToolRequest request,
        DateTimeOffset startedAt) =>
        new()
        {
            ToolId = descriptor.Id,
            ToolVersion = descriptor.Version,
            StartedAt = startedAt,
            CompletedAt = _clock.GetUtcNow(),
            Inputs = request.Inputs.ToArray(),
            Parameters = new Dictionary<string, string>(
                request.Parameters, StringComparer.Ordinal),
        };

    private static string Bound(string value) =>
        value.Length <= 500 ? value : value[..500];
}
