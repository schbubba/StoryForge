using System.Text.RegularExpressions;

namespace CronusFlow.HostedData.State;

/// <summary>
/// Explicit scope tag for shared hosted state. Every row is either tenant-scoped
/// (owned by one organization) or server-owned trusted state with a closed tag
/// list. Client input never creates the trusted form.
/// </summary>
public sealed class HostedSharedScope : IEquatable<HostedSharedScope>
{
    public const string TenantKind = "tenant";
    public const string TrustedKind = "trusted";

    private static readonly Regex SafeValuePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:@:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedTrustedTags = new(StringComparer.Ordinal)
    {
        "schema",
        "scheduler",
        "runtime-admission",
        "oauth-state",
        "merge-events",
        "background-worker",
        "cleanup",
    };

    private HostedSharedScope(string kind, string id)
    {
        Kind = kind;
        Id = id;
    }

    public string Kind { get; }

    public string Id { get; }

    public string? OrganizationId => Kind == TenantKind ? Id : null;

    public bool IsTrusted => Kind == TrustedKind;

    public static HostedSharedScope Tenant(string? organizationId)
    {
        if (!IsSafe(organizationId))
        {
            throw new HostedDataException(
                "A bounded server-verified organization id is required for tenant shared state.",
                "tenant_scope_invalid");
        }

        return new HostedSharedScope(TenantKind, organizationId!);
    }

    /// <summary>Server-owned trusted scope. Only known server tags are accepted.</summary>
    public static HostedSharedScope ServerTrusted(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || !AllowedTrustedTags.Contains(tag))
        {
            throw new HostedDataException(
                "A known server-owned trusted scope tag is required.",
                "trusted_scope_invalid");
        }

        return new HostedSharedScope(TrustedKind, tag);
    }

    public static HostedSharedScope RequireVerified(
        HostedSharedScope? verifiedScope,
        string? clientSuppliedOrganizationId)
    {
        if (verifiedScope is null)
        {
            throw new HostedDataException(
                "A verified server-side tenant or trusted scope is required.",
                "tenant_scope_missing");
        }

        if (clientSuppliedOrganizationId is not null)
        {
            throw new HostedDataException(
                "A client-supplied tenant scope is not accepted.",
                "client_scope_rejected");
        }

        if (verifiedScope.IsTrusted)
        {
            _ = ServerTrusted(verifiedScope.Id);
        }
        else
        {
            _ = Tenant(verifiedScope.Id);
        }

        return verifiedScope;
    }

    public static bool IsSafe(string? value) =>
        !string.IsNullOrWhiteSpace(value) && SafeValuePattern.IsMatch(value);

    public bool Equals(HostedSharedScope? other) =>
        other is not null
        && string.Equals(Kind, other.Kind, StringComparison.Ordinal)
        && string.Equals(Id, other.Id, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as HostedSharedScope);

    public override int GetHashCode() => HashCode.Combine(Kind, Id);
}
