using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>The package found by an identity lookup, or its diagnostics.</summary>
public sealed record WorkflowLookupResult(
    WorkflowPackageDetailDto? Package,
    IReadOnlyList<WorkflowDiagnosticDto> Diagnostics);

/// <summary>
/// Reads workflow packages for the API from the active organization's merged
/// installation and organization catalog.
/// </summary>
public sealed class WorkflowApiService
{
    private readonly WorkflowCatalog _catalog;
    private readonly WorkflowPackageLoader _loader;

    public WorkflowApiService(
        string directory,
        string? dataDirectory = null,
        WorkflowPackageLoader? loader = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        _loader = loader ?? new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        _catalog = new WorkflowCatalog(directory, dataDirectory, _loader);
    }

    /// <summary>Discovers every package visible to the active organization.</summary>
    public WorkflowListResponseDto List(string organizationId)
    {
        var discovery = _catalog.Discover(organizationId);
        return new(
            discovery.Packages.Select(item => item.ToSummary()).ToArray(),
            Diagnostics(discovery.Diagnostics));
    }

    /// <summary>Finds one visible package by identity.</summary>
    public WorkflowLookupResult Find(string organizationId, string id, string version)
    {
        var discovery = _catalog.Discover(organizationId);
        var package = discovery.Packages.FirstOrDefault(candidate =>
            string.Equals(candidate.Package.Id, id, StringComparison.Ordinal)
            && string.Equals(candidate.Package.Version, version, StringComparison.Ordinal));
        return new(
            package is null ? null : Detail(package),
            Diagnostics(discovery.Diagnostics));
    }

    /// <summary>
    /// Loads and validates one package directory below the selected visible root
    /// of the active organization.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The scope is unknown, the selected root is unavailable, or the path is
    /// empty, absolute or leaves the root.
    /// </exception>
    public WorkflowValidationResponseDto Validate(
        string organizationId,
        string path,
        string? scope = null)
    {
        var (normalized, target, root) = _catalog.ResolveValidationTarget(
            organizationId,
            path,
            scope);
        var result = _loader.Load(target);
        return new(
            normalized,
            result.IsValid,
            result.Package?.Id,
            result.Package?.Version,
            Diagnostics(WorkflowCatalog.SanitizeDiagnostics(
                result.Diagnostics,
                target,
                root)));
    }

    /// <summary>The supported step types and capabilities.</summary>
    public WorkflowContractsResponseDto Contracts()
    {
        return new(
            WorkflowStepTypeCatalog.Platform.Definitions
                .Select(type => new WorkflowStepTypeDto(
                    type.Id,
                    type.Version,
                    type.Purpose,
                    type.Description,
                    type.Inputs.Select(Port).ToArray(),
                    type.Outputs.Select(Port).ToArray(),
                    type.Configuration.Select(configuration => new WorkflowConfigurationDto(
                        configuration.Name,
                        configuration.Type.ToString().ToLowerInvariant(),
                        configuration.Required,
                        configuration.Description,
                        configuration.Default,
                        configuration.Minimum,
                        configuration.Maximum)).ToArray(),
                    new WorkflowExecutionDto(
                        type.Execution.Runtime,
                        type.Execution.Capabilities),
                    type.Validation.Select(requirement => new WorkflowValidationRequirementDto(
                        requirement.Id,
                        requirement.Description)).ToArray(),
                    type.ServiceKindPrefix,
                    type.Operation,
                    type.TemplateNames))
                .ToArray(),
            WorkflowCapabilityCatalog.Platform.Definitions
                .Select(capability => new WorkflowCapabilityDto(
                    capability.Id,
                    capability.Version,
                    capability.Description))
                .ToArray());
    }

    private static WorkflowPackageDetailDto Detail(WorkflowCatalogPackage item)
    {
        var package = item.Package;
        return new(
            package.Id,
            package.Name,
            package.Version,
            package.Description,
            package.Category,
            package.Subcategory,
            package.Schema,
            item.Path,
            package.Metadata,
            package.RuntimeContract,
            package.RequiredCapabilities,
            package.Inputs.Select(input => new WorkflowInputDto(
                input.Name,
                input.ModelPath,
                input.Required,
                input.Description)).ToArray(),
            package.Outputs.Select(output => new WorkflowOutputDto(
                output.Name,
                output.ModelPath,
                output.From)).ToArray(),
            WorkflowJsonSchemaBuilder.BuildInputs(package),
            WorkflowJsonSchemaBuilder.BuildOutputs(package),
            package.Models.Select(Model).ToArray(),
            package.Steps.Select(Step).ToArray(),
            item.Scope);
    }

    private static WorkflowModelDto Model(WorkflowModelDefinition model) => new(
        model.Id,
        model.Name,
        model.Version,
        model.Kind.ToString().ToLowerInvariant(),
        model.Description,
        model.SourcePath,
        model.Fields.Select(field => new WorkflowModelFieldDto(
            field.Name,
            field.Type.ToString().ToLowerInvariant(),
            field.Required,
            field.Description,
            field.Reference,
            field.Items is null
                ? null
                : new WorkflowModelArrayItemDto(
                    field.Items.Type.ToString().ToLowerInvariant(),
                    field.Items.Reference),
            field.Constraints)).ToArray());

    private static WorkflowStepDto Step(WorkflowStepDefinition step) => new(
        step.Id,
        step.TypeId,
        step.TypeVersion,
        step.Description,
        step.Metadata,
        step.Configuration,
        step.Inputs.Select(input => new WorkflowStepInputDto(
            input.Name,
            input.ModelPath,
            input.From)).ToArray(),
        step.Outputs.Select(output => new WorkflowStepOutputDto(
            output.Name,
            output.ModelPath)).ToArray(),
        step.DependsOn,
        step.When,
        step.ServiceKind,
        step.Operation);

    private static WorkflowPortDto Port(WorkflowPortDefinition port) => new(
        port.Name,
        port.Kind.ToString().ToLowerInvariant(),
        port.Required,
        port.Description);

    private static WorkflowDiagnosticDto[] Diagnostics(
        IReadOnlyList<WorkflowDiagnostic> diagnostics) =>
        diagnostics.Select(diagnostic => new WorkflowDiagnosticDto(
            diagnostic.Code,
            diagnostic.Message,
            diagnostic.File,
            diagnostic.Package)).ToArray();
}
