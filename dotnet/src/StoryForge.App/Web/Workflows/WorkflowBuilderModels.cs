using System.Text.Json;

namespace StoryForge.App.Web.Workflows;

/// <summary>One starter template offered when a new draft is created.</summary>
public sealed record WorkflowBuilderTemplateDto(
    string Id,
    string Name,
    string Description);

/// <summary>One saved builder draft in a list.</summary>
public sealed record WorkflowBuilderDraftSummaryDto(
    string DraftId,
    string Id,
    string Name,
    string Version,
    string Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> PublishedVersions);

/// <summary>One editable builder draft mapped to a canonical package.</summary>
public sealed record WorkflowBuilderDraftDto(
    string DraftId,
    string Schema,
    string Id,
    string Name,
    string Version,
    string Description,
    string? Category,
    string? Subcategory,
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<WorkflowInputDto> Inputs,
    IReadOnlyList<WorkflowOutputDto> Outputs,
    IReadOnlyList<WorkflowModelDto> Models,
    IReadOnlyList<WorkflowStepDto> Steps,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> PublishedVersions);

/// <summary>The editable content of a draft. Null collections become empty.</summary>
public sealed record WorkflowBuilderDraftContentDto(
    string? Schema,
    string? Id,
    string? Name,
    string? Version,
    string? Description,
    string? Category,
    string? Subcategory,
    IReadOnlyDictionary<string, string>? Metadata,
    IReadOnlyList<string>? RequiredCapabilities,
    IReadOnlyList<WorkflowInputDto>? Inputs,
    IReadOnlyList<WorkflowOutputDto>? Outputs,
    IReadOnlyList<WorkflowModelDto>? Models,
    IReadOnlyList<WorkflowStepDto>? Steps);

/// <summary>Starts a draft from a starter template or a copy of a package.</summary>
public sealed record WorkflowBuilderCreateRequestDto(
    string? Template = null,
    string? CopyFromId = null,
    string? CopyFromVersion = null);

/// <summary>One validation message anchored to the workflow, a model or a step.</summary>
public sealed record WorkflowBuilderDiagnosticDto(
    string Code,
    string Severity,
    string Message,
    string? StepId = null,
    string? ModelId = null,
    string? File = null);

/// <summary>The validation result for one draft.</summary>
public sealed record WorkflowBuilderValidationResponseDto(
    bool Valid,
    IReadOnlyList<WorkflowBuilderDiagnosticDto> Diagnostics);

/// <summary>A portable workflow package archive encoded for JSON transport.</summary>
public sealed record WorkflowBuilderExportDto(
    string FileName,
    string ContentType,
    string ContentBase64);

/// <summary>Imports a portable workflow package archive.</summary>
public sealed record WorkflowBuilderImportRequestDto(
    string FileName,
    string ContentBase64);

/// <summary>The package version created by a publish.</summary>
public sealed record WorkflowBuilderPublishResponseDto(
    string Id,
    string Version,
    string Name,
    string Path);

/// <summary>Starts a draft test run through the normal run pipeline.</summary>
public sealed record WorkflowBuilderTestRunRequestDto(
    string ProjectId,
    JsonElement? Inputs = null,
    string? Provider = null,
    string? Model = null,
    IReadOnlyDictionary<string, string>? Connections = null);

/// <summary>The stored draft, including files that are not part of the manifest.</summary>
internal sealed record WorkflowBuilderDraftRecord(
    string DraftId,
    string Schema,
    string Id,
    string Name,
    string Version,
    string Description,
    string? Category,
    string? Subcategory,
    Dictionary<string, string> Metadata,
    List<string> RequiredCapabilities,
    List<WorkflowInputDto> Inputs,
    List<WorkflowOutputDto> Outputs,
    List<WorkflowModelDto> Models,
    List<WorkflowStepDto> Steps,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    Dictionary<string, string>? AdditionalFiles = null);

/// <summary>A draft or published package failed loader validation.</summary>
public sealed class WorkflowBuilderValidationException : Exception
{
    public WorkflowBuilderValidationException(
        string message,
        IReadOnlyList<WorkflowBuilderDiagnosticDto> diagnostics)
        : base(message)
    {
        Diagnostics = diagnostics;
    }

    public IReadOnlyList<WorkflowBuilderDiagnosticDto> Diagnostics { get; }
}

/// <summary>A draft or package identity already exists and cannot be overwritten.</summary>
public sealed class WorkflowBuilderConflictException : InvalidOperationException
{
    public WorkflowBuilderConflictException(string message)
        : base(message)
    {
    }
}

/// <summary>A draft save used an If-Match value that no longer matches the stored draft.</summary>
public sealed class WorkflowBuilderPreconditionException : InvalidOperationException
{
    public WorkflowBuilderPreconditionException(string message)
        : base(message)
    {
    }
}
