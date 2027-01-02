using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.Scope;

/// <summary>
/// Default-off hosted data-plane feature flags and the enablement matrix used
/// for the Phase 3 adapters. Self-hosted mode never reads these flags and no
/// hosted route, worker, export or billing flow is enabled by default.
/// </summary>
public static class HostedDataPlaneFlags
{
    public const string ObjectStorage = "object-storage";
    public const string SecretManager = "secret-manager";
    public const string SharedState = "shared-state";
    public const string JobQueue = "job-queue";
    public const string UsageSnapshots = "usage-snapshots";
    public const string TenantExport = "tenant-export";

    public static readonly string[] All =
    [
        ObjectStorage,
        SecretManager,
        SharedState,
        JobQueue,
        UsageSnapshots,
        TenantExport,
    ];

    public static string VariableName(string area)
    {
        var normalized = area.Trim().ToLowerInvariant();
        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Unknown hosted data-plane area '{area}'.", nameof(area));
        }

        return "CRONUSFLOW_HOSTED_" + normalized.Replace('-', '_').ToUpperInvariant() + "_ENABLED";
    }

    public static bool IsEnabled(string area, Func<string, string?>? environment = null)
    {
        string variable;
        try
        {
            variable = VariableName(area);
        }
        catch (ArgumentException)
        {
            return false;
        }

        var value = (environment ?? Environment.GetEnvironmentVariable)(variable)?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }

    public static void EnsureEnabled(string area, Func<string, string?>? environment = null)
    {
        if (!IsEnabled(area, environment))
        {
            throw new HostedScopeException(
                $"Hosted data-plane area '{area}' is disabled by feature flag {VariableName(area)}.",
                "hosted_data_plane_disabled");
        }
    }

    /// <summary>Per-module scope requirement and default-off enablement matrix.</summary>
    public static IReadOnlyList<HostedEnablementMatrixRow> BuildEnablementMatrix(
        Func<string, string?>? environment = null)
    {
        var rows = new List<HostedEnablementMatrixRow>();
        foreach (var module in CronusFlowHostedModuleFlags.ModuleNames)
        {
            var scope = module switch
            {
                "platform" => HostedScopeKind.Trusted,
                _ => HostedScopeKind.Tenant,
            };
            rows.Add(new HostedEnablementMatrixRow(
                "module:" + module,
                CronusFlowHostedModuleFlags.VariableName(module),
                CronusFlowHostedModuleFlags.IsEnabled(module, environment),
                scope,
                module == "platform"
                    ? "platform-control-plane database/role isolation; no tenant RLS"
                    : "explicit organization scope on every hosted repository, worker and restore path; SQL Server RLS underneath"));
        }

        foreach (var area in All)
        {
            rows.Add(new HostedEnablementMatrixRow(
                "data-plane:" + area,
                VariableName(area),
                IsEnabled(area, environment),
                HostedScopeKind.Tenant,
                area switch
                {
                    ObjectStorage => "tenant-prefixed keys and signed URLs; explicit ObjectStorageScope",
                    SecretManager => "tenant namespace from explicit organization id; no shared global vault",
                    SharedState => "explicit tenant/trusted tag per record; multi-host lease/store checks",
                    JobQueue => "each job carries explicit tenant or trusted tag; workers claim with server scope",
                    UsageSnapshots => "explicit organization id; no prompts, secrets or raw provider content",
                    TenantExport => "explicit tenant scope; encrypted tenant-prefixed object storage; isolated restore staging",
                    _ => "explicit server-owned scope",
                }));
        }

        return rows;
    }
}

public sealed record HostedEnablementMatrixRow(
    string Name,
    string EnvironmentVariable,
    bool EnabledByDefault,
    HostedScopeKind ScopeKind,
    string ScopeRequirement);
