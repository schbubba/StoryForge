namespace StoryForge.Core.Workflows;

/// <summary>The set of platform capabilities a conductor accepts.</summary>
public sealed class WorkflowCapabilityCatalog
{
    private readonly Dictionary<string, IReadOnlyList<WorkflowCapabilityDefinition>> _byId;

    /// <summary>Creates a catalog and rejects duplicate or malformed capabilities.</summary>
    public WorkflowCapabilityCatalog(IEnumerable<WorkflowCapabilityDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        var ordered = new List<WorkflowCapabilityDefinition>();
        var versions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (!WorkflowContractRules.IsTypeId(definition.Id))
            {
                throw new ArgumentException(
                    $"Capability id '{definition.Id}' is not a lowercase dotted identifier.",
                    nameof(definitions));
            }

            if (!WorkflowContractRules.IsVersion(definition.Version))
            {
                throw new ArgumentException(
                    $"Capability '{definition.Id}' has invalid version '{definition.Version}'.",
                    nameof(definitions));
            }

            if (string.IsNullOrWhiteSpace(definition.Description))
            {
                throw new ArgumentException(
                    $"Capability '{definition.Id}@{definition.Version}' needs a description.",
                    nameof(definitions));
            }

            if (!versions.TryGetValue(definition.Id, out var known))
            {
                known = new HashSet<string>(StringComparer.Ordinal);
                versions.Add(definition.Id, known);
            }

            if (!known.Add(definition.Version))
            {
                throw new ArgumentException(
                    $"Capability '{definition.Id}@{definition.Version}' is declared twice.",
                    nameof(definitions));
            }

            ordered.Add(definition);
        }

        Definitions = ordered;
        _byId = ordered
            .GroupBy(definition => definition.Id, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<WorkflowCapabilityDefinition>)group.ToArray(),
                StringComparer.Ordinal);
    }

    /// <summary>The supported capabilities, in declaration order.</summary>
    public IReadOnlyList<WorkflowCapabilityDefinition> Definitions { get; }

    /// <summary>The built-in platform catalog.</summary>
    public static WorkflowCapabilityCatalog Platform { get; } =
        new(WorkflowCapabilities.Platform);

    /// <summary>
    /// True when the id exists and either no version was requested or that
    /// exact version is supported.
    /// </summary>
    public bool Supports(string id, string? version)
    {
        return _byId.TryGetValue(id, out var definitions)
            && (version is null
                || definitions.Any(definition => definition.Version == version));
    }

    /// <summary>The supported versions of one capability, in declaration order.</summary>
    public IReadOnlyList<string> SupportedVersions(string id)
    {
        return _byId.TryGetValue(id, out var definitions)
            ? definitions.Select(definition => definition.Version).ToArray()
            : [];
    }
}
