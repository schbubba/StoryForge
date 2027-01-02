using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Progressive hosted-enablement flags for the module SQL Server providers.
/// Every module is disabled by default and fails closed until an explicit
/// operator setting enables it. Self-hosted SQLite never reads these flags.
/// </summary>
public static class CronusFlowHostedModuleFlags
{
    public static readonly string[] ModuleNames =
    [
        "platform",
        "workforce",
        "operations",
        "calendar",
        "email",
        "databases",
        "reporting",
        "webhooks",
    ];

    public static string VariableName(string moduleName) =>
        $"CRONUSFLOW_HOSTED_MODULE_{Normalize(moduleName)}_ENABLED";

    public static bool IsEnabled(string moduleName, Func<string, string?>? environment = null)
    {
        var normalized = Normalize(moduleName);
        if (!ModuleNames.Contains(normalized, StringComparer.Ordinal))
        {
            return false;
        }

        var value = (environment ?? Environment.GetEnvironmentVariable)(VariableName(normalized))?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }

    public static void EnsureEnabled(string moduleName, Func<string, string?>? environment = null)
    {
        if (!IsEnabled(moduleName, environment))
        {
            throw new CronusFlowSchemaException(
                $"Hosted module '{moduleName}' is disabled by feature flag {VariableName(moduleName)}.",
                "hosted_module_disabled");
        }
    }

    private static string Normalize(string moduleName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);
        return moduleName.Trim().ToLowerInvariant();
    }
}
