using System.Text.Json;

namespace StoryForge.App.Web.Batches;

/// <summary>Starts one batch of runs from a workflow and a list of inputs.</summary>
public sealed record BatchCreateRequestDto(
    string ProjectId,
    string WorkflowId,
    string Version,
    IReadOnlyList<BatchItemDto>? Items,
    string? Provider = null,
    string? Model = null,
    IReadOnlyDictionary<string, string>? Connections = null);

/// <summary>The inputs of one child run. An unset value means no inputs.</summary>
public sealed record BatchItemDto(JsonElement? Inputs);

/// <summary>One child run of a batch.</summary>
public sealed record BatchChildDto(string RunId, string Status);

/// <summary>One batch in a list.</summary>
public sealed record BatchSummaryDto(
    string BatchId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string Status,
    int RunCount,
    DateTimeOffset CreatedAt);

/// <summary>A batch with its child runs.</summary>
public sealed record BatchDetailDto(
    string BatchId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<BatchChildDto> Runs);
