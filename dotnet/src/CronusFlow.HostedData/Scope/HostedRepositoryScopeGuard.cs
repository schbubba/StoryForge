using System.Reflection;
using System.Runtime.CompilerServices;

namespace CronusFlow.HostedData.Scope;

/// <summary>Scope requirement declared on a hosted repository or writer.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, Inherited = false)]
public sealed class HostedScopeRequiredAttribute : Attribute
{
    public HostedScopeRequiredAttribute(HostedScopeKind kind)
    {
        Kind = kind;
        AllowedTrustedPurposes = [];
    }

    public HostedScopeRequiredAttribute(HostedScopeKind kind, string[]? allowedTrustedPurposes)
    {
        Kind = kind;
        AllowedTrustedPurposes = allowedTrustedPurposes ?? [];
    }

    public HostedScopeKind Kind { get; }

    public IReadOnlyList<string> AllowedTrustedPurposes { get; }
}

/// <summary>
/// Marker for a hosted repository or writer that requires an explicit tenant
/// or trusted scope on every operation. New hosted repositories must implement
/// this marker or annotate the contract. The guard test scans for new
/// unscoped repositories/writers.
/// </summary>
public interface IHostedScopedRepository
{
    HostedScope? LastVerifiedScope { get; }
}

/// <summary>
/// Reflection guard used by tests and diagnostics to fail when a new hosted
/// repository or writer does not expose an explicit scope requirement.
/// </summary>
public static class HostedRepositoryScopeGuard
{
    private static readonly string[] ScopeParameterNames =
    [
        "organizationId",
        "organization_id",
        "tenantId",
        "scope",
        "hostedScope",
    ];

    private static readonly string[] ExemptTypeNameSuffixes =
    [
        "Options",
        "Exception",
        "Record",
        "Model",
        "Request",
        "Result",
        "Policy",
        "Rules",
        "Factory",
        "Guard",
    ];

    public static IReadOnlyList<string> FindUnscopedTypes(
        IEnumerable<Assembly> assemblies,
        bool requireHostedNamespace = true)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var violations = new List<string>();
        foreach (var assembly in assemblies.Where(item => item is not null).Distinct())
        {
            foreach (var type in SafeTypes(assembly))
            {
                violations.AddRange(ValidateType(type, requireHostedNamespace));
            }
        }

        return violations;
    }

    public static IReadOnlyList<string> ValidateType(Type type, bool requireHostedNamespace = true)
    {
        ArgumentNullException.ThrowIfNull(type);
        var violations = new List<string>();
        if (!type.IsClass
            || type.IsAbstract
            || IsExempt(type))
        {
            return violations;
        }

        if (requireHostedNamespace && !type.IsPublic)
        {
            return violations;
        }

        if (!LooksLikeHostedRepositoryOrWriter(type, requireHostedNamespace))
        {
            return violations;
        }

        if (type.GetCustomAttribute<HostedScopeRequiredAttribute>(inherit: true) is not null
            || typeof(IHostedScopedRepository).IsAssignableFrom(type))
        {
            return violations;
        }

        var publicMethods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName
                && method.GetCustomAttribute<CompilerGeneratedAttribute>() is null
                && method.DeclaringType == type)
            .ToArray();
        if (publicMethods.Length == 0)
        {
            return violations;
        }

        var scopedCount = publicMethods.Count(HasExplicitScope);
        if (scopedCount == 0)
        {
            violations.Add(
                $"{type.FullName} is a hosted repository/writer but has no explicit organization or scope parameter and is not marked [HostedScopeRequired] or IHostedScopedRepository.");
        }

        return violations;
    }

    private static bool LooksLikeHostedRepositoryOrWriter(Type type, bool requireHostedNamespace)
    {
        if (requireHostedNamespace && !IsHostedDataPlaneType(type))
        {
            return false;
        }

        var name = type.Name;
        return name.EndsWith("Repository", StringComparison.Ordinal)
            || name.EndsWith("Writer", StringComparison.Ordinal)
            || name.EndsWith("Store", StringComparison.Ordinal)
            || name.EndsWith("Queue", StringComparison.Ordinal)
            || name.EndsWith("SecretManager", StringComparison.Ordinal)
            || name.EndsWith("SnapshotService", StringComparison.Ordinal)
            || name.EndsWith("LogStore", StringComparison.Ordinal);
    }

    private static bool IsHostedDataPlaneType(Type type)
    {
        var ns = type.Namespace ?? string.Empty;
        if (ns.StartsWith("CronusFlow.HostedData", StringComparison.Ordinal)
            || ns.StartsWith("CronusFlow.RawStore.SqlServer", StringComparison.Ordinal)
            || ns.StartsWith("CronusFlow.App.Web.Hosted", StringComparison.Ordinal)
            || ns.Contains(".Data.SqlServer", StringComparison.Ordinal)
            || ns.Contains(".Hosted", StringComparison.Ordinal))
        {
            return true;
        }

        // Module provider-neutral data assemblies are shared by hosted SQL
        // Server and self-hosted SQLite paths, so their repositories/writers
        // must also declare an explicit organization or scope requirement.
        if (ns.StartsWith("CronusFlow.", StringComparison.Ordinal)
            && (ns.Contains(".Data", StringComparison.Ordinal)
                || ns.StartsWith("CronusFlow.Platform", StringComparison.Ordinal)
                || ns.StartsWith("CronusFlow.Identity", StringComparison.Ordinal)))
        {
            return true;
        }

        // Hosted types added to the host app must carry a Hosted* name or live
        // in a Hosted namespace; self-hosted process-local helpers stay exempt.
        return type.Name.StartsWith("Hosted", StringComparison.Ordinal);
    }

    private static bool IsExempt(Type type)
    {
        var name = type.Name;
        if (ExemptTypeNameSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal)))
        {
            return true;
        }

        // Read-only metadata/schema helpers do not write tenant data.
        return name.EndsWith("Schema", StringComparison.Ordinal)
            || name.EndsWith("Catalog", StringComparison.Ordinal)
            || name.EndsWith("Protector", StringComparison.Ordinal)
            || name.EndsWith("Names", StringComparison.Ordinal);
    }

    private static bool HasExplicitScope(MethodInfo method)
    {
        if (method.GetParameters().Any(parameter =>
                ScopeParameterNames.Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)
                || string.Equals(parameter.ParameterType.Name, nameof(HostedScope), StringComparison.Ordinal)
                || string.Equals(parameter.ParameterType.Name, "DataScope", StringComparison.Ordinal)
                || string.Equals(parameter.ParameterType.Name, "ObjectStorageScope", StringComparison.Ordinal)))
        {
            return true;
        }

        var hasOrganization = method.GetParameters().Any(parameter =>
            string.Equals(parameter.ParameterType.Name, "String", StringComparison.Ordinal)
            && parameter.Name is not null
            && (parameter.Name.Contains("organization", StringComparison.OrdinalIgnoreCase)
                || parameter.Name.Contains("tenant", StringComparison.OrdinalIgnoreCase)));
        var hasTrusted = method.GetParameters().Any(parameter =>
            parameter.Name is not null
            && parameter.Name.Contains("trusted", StringComparison.OrdinalIgnoreCase));
        var hasScopeCarrier = method.GetParameters().Any(parameter =>
            parameter.ParameterType.IsClass
            && parameter.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Any(property =>
                    property.Name is "OrganizationId" or "Trusted"
                    || property.Name.Contains("Scope", StringComparison.Ordinal)));
        return hasOrganization || hasTrusted || hasScopeCarrier;
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes().Where(type => type.IsPublic && !type.IsNested);
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null && type.IsPublic && !type.IsNested)!;
        }
    }
}
