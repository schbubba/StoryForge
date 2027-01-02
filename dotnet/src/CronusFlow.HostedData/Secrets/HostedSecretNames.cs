using System.Text.RegularExpressions;
using CronusFlow.Platform;

namespace CronusFlow.HostedData.Secrets;

/// <summary>Validation and parsing for tenant-namespaced hosted secret names.</summary>
public static class HostedSecretNames
{
    public const string HostedPrefix = "vault://hosted/";
    public const int MaxNameLength = 450;
    public const int MaxReferenceLength = 512;

    private static readonly Regex SafeSegment = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:@-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VaultReference = new(
        "^vault://[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}(/[A-Za-z0-9][A-Za-z0-9_.:@-]{0,127}){1,8}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string RequireOrganizationId(string? organizationId) =>
        PlatformRules.RequireId(organizationId, nameof(organizationId));

    public static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new HostedDataException("A hosted secret name is required.", "secret_name_invalid");
        }

        var trimmed = name.Trim();
        if (trimmed.Length > MaxNameLength
            || trimmed.Any(char.IsControl)
            || trimmed.Contains('\0')
            || trimmed.Contains("..", StringComparison.Ordinal))
        {
            throw new HostedDataException("The hosted secret name is not valid.", "secret_name_invalid");
        }

        if (trimmed.StartsWith("vault://", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmed.Length > MaxReferenceLength || !VaultReference.IsMatch(trimmed))
            {
                throw new HostedDataException(
                    "The hosted secret reference is not a valid vault:// reference.",
                    "secret_reference_invalid");
            }

            return trimmed;
        }

        var segments = trimmed.Split('/');
        if (segments.Length is < 1 or > 8
            || segments.Any(segment => !SafeSegment.IsMatch(segment)))
        {
            throw new HostedDataException(
                "The hosted secret name must contain bounded safe segments.",
                "secret_name_invalid");
        }

        return trimmed;
    }

    public static bool IsSecretReference(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Trim().StartsWith("vault://", StringComparison.OrdinalIgnoreCase)
        && VaultReference.IsMatch(value.Trim());

    /// <summary>Returns the tenant organization embedded in a canonical vault reference, if any.</summary>
    public static bool TryGetEmbeddedOrganization(string? reference, out string organizationId)
    {
        organizationId = string.Empty;
        if (!IsSecretReference(reference))
        {
            return false;
        }

        var normalized = reference!.Trim();
        if (normalized.StartsWith(HostedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var part = normalized[HostedPrefix.Length..].Split('/')[0];
            if (SafeSegment.IsMatch(part))
            {
                organizationId = part;
                return true;
            }

            return false;
        }

        var segments = normalized["vault://".Length..].Split('/');
        if (segments.Length == 3
            && segments[0] is "email" or "databases" or "integrations" or "calendar"
            && SafeSegment.IsMatch(segments[1]))
        {
            organizationId = segments[1];
            return true;
        }

        if (segments.Length == 4
            && segments[0] == "webhooks"
            && segments[1] is "subscriptions" or "inbound"
            && SafeSegment.IsMatch(segments[2]))
        {
            organizationId = segments[2];
            return true;
        }

        return false;
    }

    public static string ForTenant(string organizationId, string name)
    {
        var org = RequireOrganizationId(organizationId);
        var safeName = RequireName(name);
        if (IsSecretReference(safeName))
        {
            if (TryGetEmbeddedOrganization(safeName, out var embedded)
                && !string.Equals(embedded, org, StringComparison.Ordinal))
            {
                throw new HostedDataException(
                    "The secret reference belongs to a different organization.",
                    "secret_tenant_mismatch");
            }

            return safeName;
        }

        return $"{HostedPrefix}{org}/{safeName}";
    }

    public static string RequireActor(string? actorId) =>
        PlatformRules.RequireId(actorId, nameof(actorId));
}
