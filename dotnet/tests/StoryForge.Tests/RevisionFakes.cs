using StoryForge.App.Web.Artifacts;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

internal sealed class FakeReviser : IArtifactReviser
{
    public string? Model { get; private set; }

    public string? Instruction { get; private set; }

    public string Content { get; private set; } = string.Empty;

    public Task<string?> ReviseAsync(
        string revisionId,
        string artifactId,
        int version,
        string mediaType,
        string content,
        string instruction,
        string? model,
        CancellationToken cancellationToken)
    {
        Model = model;
        Instruction = instruction;
        Content = content;
        return Task.FromResult<string?>("{\"title\":\"B\"}");
    }
}

internal sealed class SlowReviser : IArtifactReviser
{
    public async Task<string?> ReviseAsync(
        string revisionId,
        string artifactId,
        int version,
        string mediaType,
        string content,
        string instruction,
        string? model,
        CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        return "{}";
    }
}

internal sealed class CapturingStepRuntime : IWorkflowStepRuntime
{
    public WorkflowStepRequest? Request { get; private set; }

    public Task<WorkflowStepResponse> ExecuteAsync(
        WorkflowStepRequest request,
        CancellationToken cancellationToken = default)
    {
        Request = request;
        return Task.FromResult(new WorkflowStepResponse(
            "succeeded",
            new Dictionary<string, System.Text.Json.Nodes.JsonNode?>(StringComparer.Ordinal)
            {
                ["text"] = System.Text.Json.Nodes.JsonValue.Create("{\"title\":\"B\"}"),
            },
            [],
            Model: request.Model));
    }
}

internal sealed class ProseReviser : IArtifactReviser
{
    public Task<string?> ReviseAsync(
        string revisionId,
        string artifactId,
        int version,
        string mediaType,
        string content,
        string instruction,
        string? model,
        CancellationToken cancellationToken) =>
        Task.FromResult<string?>("Here is a new title for you.");
}

internal sealed class FailingReviser : IArtifactReviser
{
    public Task<string?> ReviseAsync(
        string revisionId,
        string artifactId,
        int version,
        string mediaType,
        string content,
        string instruction,
        string? model,
        CancellationToken cancellationToken) =>
        throw new ArtifactRevisionFailedException("The revision failed.");
}
