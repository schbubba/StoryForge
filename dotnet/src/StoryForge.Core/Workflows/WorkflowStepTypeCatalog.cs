using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace StoryForge.Core.Workflows;

/// <summary>The set of step types a conductor accepts.</summary>
public sealed class WorkflowStepTypeCatalog
{
    private readonly Dictionary<string, WorkflowStepTypeDefinition> _byKey =
        new(StringComparer.Ordinal);

    /// <summary>Creates a catalog and rejects duplicate or malformed contracts.</summary>
    public WorkflowStepTypeCatalog(IEnumerable<WorkflowStepTypeDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        var ordered = new List<WorkflowStepTypeDefinition>();
        foreach (var definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (!WorkflowContractRules.IsTypeId(definition.Id))
            {
                throw new ArgumentException(
                    $"Step type id '{definition.Id}' is not a lowercase dotted identifier.",
                    nameof(definitions));
            }

            if (!WorkflowContractRules.IsVersion(definition.Version))
            {
                throw new ArgumentException(
                    $"Step type '{definition.Id}' has invalid version '{definition.Version}'.",
                    nameof(definitions));
            }

            if (!_byKey.TryAdd(definition.Id + "@" + definition.Version, definition))
            {
                throw new ArgumentException(
                    $"Step type '{definition.Id}@{definition.Version}' is declared twice.",
                    nameof(definitions));
            }

            ValidateDefinition(definition);
            ordered.Add(definition);
        }

        Definitions = ordered;
    }

    /// <summary>The supported contracts, in declaration order.</summary>
    public IReadOnlyList<WorkflowStepTypeDefinition> Definitions { get; }

    /// <summary>The built-in platform catalog.</summary>
    public static WorkflowStepTypeCatalog Platform { get; } =
        new(WorkflowStepTypes.Platform);

    /// <summary>Finds one exact step type and version.</summary>
    public bool TryGet(
        string id,
        string version,
        [NotNullWhen(true)] out WorkflowStepTypeDefinition? definition)
    {
        return _byKey.TryGetValue(id + "@" + version, out definition);
    }

    private static void ValidateDefinition(WorkflowStepTypeDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Purpose)
            || string.IsNullOrWhiteSpace(definition.Description))
        {
            throw new ArgumentException(
                $"Step type '{definition.Id}' needs a purpose and description.");
        }

        if (definition.Inputs is null || definition.Outputs is null)
        {
            throw new ArgumentException(
                $"Step type '{definition.Id}' must declare its ports.");
        }

        ValidatePorts(definition.Id, definition.Inputs, "input");
        ValidatePorts(definition.Id, definition.Outputs, "output");

        if (definition.Configuration is null)
        {
            throw new ArgumentException(
                $"Step type '{definition.Id}' must declare its configuration.");
        }

        var configurationNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var configuration in definition.Configuration)
        {
            if (configuration is null
                || !WorkflowContractRules.IsFieldName(configuration.Name)
                || !configurationNames.Add(configuration.Name))
            {
                throw new ArgumentException(
                    $"Step type '{definition.Id}' has an invalid or duplicate configuration name.");
            }

            ValidateConfigurationRange(definition.Id, configuration);
        }

        if (definition.Execution is null
            || string.IsNullOrWhiteSpace(definition.Execution.Runtime)
            || definition.Execution.Capabilities is null
            || definition.Execution.Capabilities.Any(capability => !WorkflowContractRules.IsTypeId(capability)))
        {
            throw new ArgumentException(
                $"Step type '{definition.Id}' has invalid execution requirements.");
        }

        if (definition.Validation is null)
        {
            throw new ArgumentException(
                $"Step type '{definition.Id}' must declare its validation requirements.");
        }

        var validationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var validation in definition.Validation)
        {
            if (validation is null
                || !WorkflowContractRules.IsTypeId(validation.Id)
                || string.IsNullOrWhiteSpace(validation.Description)
                || !validationIds.Add(validation.Id))
            {
                throw new ArgumentException(
                    $"Step type '{definition.Id}' has an invalid or duplicate validation requirement.");
            }
        }
    }

    private static void ValidateConfigurationRange(
        string stepTypeId,
        WorkflowConfigurationDefinition configuration)
    {
        if (configuration.Minimum is { } minimum
            && configuration.Maximum is { } maximum
            && minimum > maximum)
        {
            throw new ArgumentException(
                $"Step type '{stepTypeId}' configuration '{configuration.Name}' has a minimum ({minimum}) above its maximum ({maximum}).");
        }

        if (configuration.Default is not { } declared)
        {
            return;
        }

        if (configuration.Type is not (WorkflowFieldType.Integer or WorkflowFieldType.Number))
        {
            return;
        }

        if (!TryParseNumericDefault(configuration.Type, declared, out var value))
        {
            throw new ArgumentException(
                $"Step type '{stepTypeId}' configuration '{configuration.Name}' default '{declared}' is not a valid {configuration.Type}.");
        }

        if (configuration.Minimum is { } lower && value < (double)lower)
        {
            throw new ArgumentException(
                $"Step type '{stepTypeId}' configuration '{configuration.Name}' default '{declared}' is below its minimum {lower}.");
        }

        if (configuration.Maximum is { } upper && value > (double)upper)
        {
            throw new ArgumentException(
                $"Step type '{stepTypeId}' configuration '{configuration.Name}' default '{declared}' is above its maximum {upper}.");
        }
    }

    private static bool TryParseNumericDefault(
        WorkflowFieldType type,
        string declared,
        out double value)
    {
        if (type == WorkflowFieldType.Integer
            && long.TryParse(
                declared,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var integer))
        {
            value = integer;
            return true;
        }

        if (type == WorkflowFieldType.Number
            && double.TryParse(
                declared,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var number)
            && double.IsFinite(number))
        {
            value = number;
            return true;
        }

        value = 0;
        return false;
    }

    private static void ValidatePorts(
        string stepTypeId,
        IReadOnlyList<WorkflowPortDefinition> ports,
        string kind)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var port in ports)
        {
            if (port is null
                || !WorkflowContractRules.IsFieldName(port.Name)
                || !names.Add(port.Name))
            {
                throw new ArgumentException(
                    $"Step type '{stepTypeId}' has an invalid or duplicate {kind} port name.");
            }
        }
    }
}
