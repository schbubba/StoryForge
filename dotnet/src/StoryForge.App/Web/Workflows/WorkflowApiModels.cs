using System.Text.Json.Nodes;

namespace StoryForge.App.Web.Workflows;

/// <summary>One workflow package in a discovery response.</summary>
public sealed record WorkflowPackageSummaryDto(
    string Id,
    string Name,
    string Version,
    string Description,
    string? Category,
    string? Subcategory,
    string Path,
    IReadOnlyDictionary<string, string> Metadata,
    string Scope);

/// <summary>A workflow package with its models and steps.</summary>
public sealed record WorkflowPackageDetailDto(
    string Id,
    string Name,
    string Version,
    string Description,
    string? Category,
    string? Subcategory,
    string Schema,
    string Path,
    IReadOnlyDictionary<string, string> Metadata,
    string RuntimeContract,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<WorkflowInputDto> Inputs,
    IReadOnlyList<WorkflowOutputDto> Outputs,
    JsonObject InputSchema,
    JsonObject OutputSchema,
    IReadOnlyList<WorkflowModelDto> Models,
    IReadOnlyList<WorkflowStepDto> Steps,
    string Scope);

/// <summary>One named input supplied when a run starts.</summary>
public sealed record WorkflowInputDto(
    string Name,
    string Model,
    bool Required,
    string? Description);

/// <summary>One named final output of a workflow and the step output it reads.</summary>
public sealed record WorkflowOutputDto(
    string Name,
    string Model,
    string From);

/// <summary>One declarative data model in a package.</summary>
public sealed record WorkflowModelDto(
    string Id,
    string Name,
    string Version,
    string Kind,
    string Description,
    string Path,
    IReadOnlyList<WorkflowModelFieldDto> Fields);

/// <summary>One field of a declarative data model.</summary>
public sealed record WorkflowModelFieldDto(
    string Name,
    string Type,
    bool Required,
    string? Description,
    string? Model,
    WorkflowModelArrayItemDto? Items,
    IReadOnlyDictionary<string, string> Constraints);

/// <summary>The declared shape of one array item.</summary>
public sealed record WorkflowModelArrayItemDto(
    string Type,
    string? Model);

/// <summary>One configured step in a workflow package.</summary>
public sealed record WorkflowStepDto(
    string Id,
    string Type,
    string Version,
    string Description,
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyDictionary<string, string> Configuration,
    IReadOnlyList<WorkflowStepInputDto> Inputs,
    IReadOnlyList<WorkflowStepOutputDto> Outputs,
    IReadOnlyList<string> DependsOn,
    string? When,
    string? ServiceKind = null,
    string? Operation = null);

/// <summary>One input of a configured step.</summary>
public sealed record WorkflowStepInputDto(
    string Name,
    string? Model,
    string? From);

/// <summary>One output of a configured step.</summary>
public sealed record WorkflowStepOutputDto(
    string Name,
    string Model);

/// <summary>One package validation message.</summary>
public sealed record WorkflowDiagnosticDto(
    string Code,
    string Message,
    string? File,
    string? Package);

/// <summary>Every valid package and every discovery diagnostic.</summary>
public sealed record WorkflowListResponseDto(
    IReadOnlyList<WorkflowPackageSummaryDto> Packages,
    IReadOnlyList<WorkflowDiagnosticDto> Diagnostics);

/// <summary>A package-relative directory to validate.</summary>
public sealed record WorkflowValidationRequestDto(string Path, string? Scope = null);

/// <summary>The result of validating one package directory.</summary>
public sealed record WorkflowValidationResponseDto(
    string Path,
    bool Valid,
    string? Id,
    string? Version,
    IReadOnlyList<WorkflowDiagnosticDto> Diagnostics);

/// <summary>An API error with any package diagnostics that explain it.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(WorkflowErrorResponseDtoJsonConverter))]
public sealed record WorkflowErrorResponseDto(
    string Error,
    IReadOnlyList<WorkflowDiagnosticDto> Diagnostics,
    string? Code = null,
    string? TraceId = null);

/// <summary>The supported step types and capabilities.</summary>
public sealed record WorkflowContractsResponseDto(
    IReadOnlyList<WorkflowStepTypeDto> StepTypes,
    IReadOnlyList<WorkflowCapabilityDto> Capabilities);

/// <summary>One supported step type.</summary>
public sealed record WorkflowStepTypeDto(
    string Id,
    string Version,
    string Purpose,
    string Description,
    IReadOnlyList<WorkflowPortDto> Inputs,
    IReadOnlyList<WorkflowPortDto> Outputs,
    IReadOnlyList<WorkflowConfigurationDto> Configuration,
    WorkflowExecutionDto Execution,
    IReadOnlyList<WorkflowValidationRequirementDto> Validation,
    string? ServiceKindPrefix = null,
    string? Operation = null,
    IReadOnlyList<string>? TemplateNames = null);

/// <summary>One input or output port of a step type.</summary>
public sealed record WorkflowPortDto(
    string Name,
    string Kind,
    bool Required,
    string Description);

/// <summary>One configuration value accepted by a step type.</summary>
public sealed record WorkflowConfigurationDto(
    string Name,
    string Type,
    bool Required,
    string Description,
    string? Default = null,
    decimal? Minimum = null,
    decimal? Maximum = null);

/// <summary>What the runtime must provide to execute a step type.</summary>
public sealed record WorkflowExecutionDto(
    string Runtime,
    IReadOnlyList<string> Capabilities);

/// <summary>A validation rule that every use of a step type must satisfy.</summary>
public sealed record WorkflowValidationRequirementDto(
    string Id,
    string Description);

/// <summary>One supported platform capability.</summary>
public sealed record WorkflowCapabilityDto(
    string Id,
    string Version,
    string Description);
