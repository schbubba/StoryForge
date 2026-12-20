using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>The package found by an identity lookup, or its diagnostics.</summary>
public sealed record WorkflowLookupResult(
    WorkflowPackageDetailDto? Package,
    IReadOnlyList<WorkflowDiagnosticDto> Diagnostics);

/// <summary>
/// Reads workflow packages for the API. It calls the conductor loader and
/// catalogs and maps their records to stable API shapes.
/// </summary>
public sealed class WorkflowApiService
{
    private readonly string _root;
    private readonly WorkflowPackageLoader _loader;

    public WorkflowApiService(string directory, WorkflowPackageLoader? loader = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        _root = Path.GetFullPath(directory);
        _loader = loader ?? new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
    }

    /// <summary>Discovers every valid package below the configured root.</summary>
    public WorkflowListResponseDto List()
    {
        var discovery = _loader.Discover(_root);
        return new(
            discovery.Packages.Select(Summary).ToArray(),
            Diagnostics(discovery.Diagnostics));
    }

    /// <summary>Finds one valid package by identity.</summary>
    public WorkflowLookupResult Find(string id, string version)
    {
        var discovery = _loader.Discover(_root);
        var package = discovery.Packages.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.Ordinal)
            && string.Equals(candidate.Version, version, StringComparison.Ordinal));
        return new(
            package is null ? null : Detail(package),
            Diagnostics(discovery.Diagnostics));
    }

    /// <summary>Loads and validates one package directory below the root.</summary>
    /// <exception cref="ArgumentException">The path is empty, absolute or leaves the root.</exception>
    public WorkflowValidationResponseDto Validate(string path)
    {
        var (normalized, target) = Resolve(path);
        var result = _loader.Load(target);
        return new(
            normalized,
            result.IsValid,
            result.Package?.Id,
            result.Package?.Version,
            Diagnostics(result.Diagnostics));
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

    private WorkflowPackageSummaryDto Summary(WorkflowPackage package) => new(
        package.Id,
        package.Name,
        package.Version,
        package.Description,
        package.Category,
        package.Subcategory,
        Relative(package.RootDirectory),
        package.Metadata);

    private WorkflowPackageDetailDto Detail(WorkflowPackage package) => new(
        package.Id,
        package.Name,
        package.Version,
        package.Description,
        package.Category,
        package.Subcategory,
        package.Schema,
        Relative(package.RootDirectory),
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
        package.Steps.Select(Step).ToArray());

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

    private WorkflowDiagnosticDto[] Diagnostics(
        IReadOnlyList<WorkflowDiagnostic> diagnostics) =>
        diagnostics.Select(diagnostic => new WorkflowDiagnosticDto(
            diagnostic.Code,
            Sanitize(diagnostic.Message),
            diagnostic.File,
            diagnostic.Package)).ToArray();

    /// <summary>
    /// The conductor can name the configured directory in a discovery error.
    /// The API reports package-relative context, so the absolute root is removed.
    /// </summary>
    private string Sanitize(string message)
    {
        return message
            .Replace(_root, ".", StringComparison.OrdinalIgnoreCase)
            .Replace(_root.Replace('\\', '/'), ".", StringComparison.OrdinalIgnoreCase);
    }

    private string Relative(string directory)
    {
        var relative = Path.GetRelativePath(_root, directory);
        return string.IsNullOrEmpty(relative) ? "." : relative.Replace('\\', '/');
    }

    /// <summary>
    /// Validates a package-relative path and returns its canonical relative form
    /// and its absolute directory. A single dot names the configured root.
    /// </summary>
    private (string Relative, string Absolute) Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A package-relative path is required.", nameof(path));
        }

        var raw = path.Trim().Replace('\\', '/');
        if (raw == ".")
        {
            return (".", _root);
        }

        if (raw.StartsWith('/') || Path.IsPathRooted(path))
        {
            throw new ArgumentException(
                "The path must be a package directory below the workflow root.",
                nameof(path));
        }

        var segments = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0
            || segments.Any(segment =>
                segment is "." or ".." || segment.Contains(':') || string.IsNullOrWhiteSpace(segment)))
        {
            throw new ArgumentException(
                "The path must not contain '.' or '..' segments.",
                nameof(path));
        }

        var normalized = string.Join('/', segments);
        string target;
        try
        {
            target = Path.GetFullPath(Path.Combine(
                _root,
                normalized.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException(
                "The path must stay inside the workflow root.",
                nameof(path),
                exception);
        }

        var contained = Path.GetRelativePath(_root, target);
        if (contained == ".."
            || contained.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(contained))
        {
            throw new ArgumentException(
                "The path must stay inside the workflow root.",
                nameof(path));
        }

        return (normalized, target);
    }
}
