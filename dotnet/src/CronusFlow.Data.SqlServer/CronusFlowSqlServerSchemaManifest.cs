using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

public sealed record CronusFlowSqlServerUpgradeStep
{
    public CronusFlowSqlServerUpgradeStep(
        string id,
        int fromVersion,
        int toVersion,
        string description,
        string sql)
    {
        if (string.IsNullOrWhiteSpace(id)
            || id.Length > 128
            || !IdPattern.IsMatch(id))
        {
            throw new ArgumentException("A bounded upgrade step id is required.", nameof(id));
        }

        if (fromVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(fromVersion));
        }

        if (toVersion != fromVersion + 1)
        {
            throw new ArgumentException("Upgrade steps must advance exactly one schema version.", nameof(toVersion));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        Id = id;
        FromVersion = fromVersion;
        ToVersion = toVersion;
        Description = description?.Trim() ?? string.Empty;
        Sql = sql;
        Checksum = ComputeChecksum(id, fromVersion, toVersion, sql);
    }

    private static readonly Regex IdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public string Id { get; }

    public int FromVersion { get; }

    public int ToVersion { get; }

    public string Description { get; }

    public string Sql { get; }

    public string Checksum { get; }

    private static string ComputeChecksum(string id, int fromVersion, int toVersion, string sql)
    {
        var bytes = Encoding.UTF8.GetBytes($"{id}\n{fromVersion}\n{toVersion}\n{sql}");
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}

public sealed class CronusFlowSqlServerSchemaManifest
{
    private static readonly Regex ModulePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public CronusFlowSqlServerSchemaManifest(
        string moduleName,
        int schemaVersion,
        IEnumerable<CronusFlowSqlServerUpgradeStep>? steps = null)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || !ModulePattern.IsMatch(moduleName))
        {
            throw new ArgumentException("A bounded module name is required.", nameof(moduleName));
        }

        if (schemaVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion));
        }

        ModuleName = moduleName;
        SchemaVersion = schemaVersion;
        var ordered = (steps ?? [])
            .OrderBy(step => step.FromVersion)
            .ToArray();
        if (ordered.Any(step => step is null))
        {
            throw new ArgumentException("Upgrade steps cannot contain null values.", nameof(steps));
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var fromVersions = new HashSet<int>();
        foreach (var step in ordered)
        {
            if (!ids.Add(step.Id))
            {
                throw new ArgumentException($"Duplicate upgrade step id '{step.Id}'.", nameof(steps));
            }

            if (!fromVersions.Add(step.FromVersion))
            {
                throw new ArgumentException(
                    $"More than one upgrade step starts at version {step.FromVersion}.",
                    nameof(steps));
            }

            if (step.ToVersion > schemaVersion)
            {
                throw new ArgumentException(
                    $"Upgrade step '{step.Id}' targets version {step.ToVersion}, beyond manifest version {schemaVersion}.",
                    nameof(steps));
            }
        }

        Steps = ordered;
        ManifestHash = ComputeManifestHash(ModuleName, SchemaVersion, ordered);
    }

    public string ModuleName { get; }

    public int SchemaVersion { get; }

    public string Provider => "sqlserver";

    public IReadOnlyList<CronusFlowSqlServerUpgradeStep> Steps { get; }

    public string ManifestHash { get; }

    public IReadOnlyList<CronusFlowSqlServerUpgradeStep> GetUpgradePath(int fromVersion)
    {
        if (fromVersion < 1)
        {
            throw new CronusFlowSchemaException("The existing schema version is not valid.", "schema_unrecognized");
        }

        if (fromVersion > SchemaVersion)
        {
            throw new CronusFlowSchemaException(
                $"The schema for module '{ModuleName}' is version {fromVersion}, newer than this build supports ({SchemaVersion}).",
                "schema_version_newer");
        }

        var path = new List<CronusFlowSqlServerUpgradeStep>();
        var current = fromVersion;
        while (current < SchemaVersion)
        {
            var step = Steps.SingleOrDefault(item => item.FromVersion == current);
            if (step is null || step.ToVersion != current + 1)
            {
                throw new CronusFlowSchemaException(
                    $"No ordered upgrade step exists for module '{ModuleName}' from version {current} to {SchemaVersion}.",
                    "schema_upgrade_missing");
            }

            path.Add(step);
            current = step.ToVersion;
        }

        return path;
    }

    public static void ValidateCompatibility(
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(manifest);
        if (descriptor.Provider != CronusFlowDataProvider.SqlServer)
        {
            throw new CronusFlowSchemaException(
                $"Module '{descriptor.ModuleName}' is not a SQL Server descriptor.",
                "schema_provider_mismatch");
        }

        if (!string.Equals(descriptor.ModuleName, definition.ModuleName, StringComparison.Ordinal)
            || !string.Equals(descriptor.ModuleName, manifest.ModuleName, StringComparison.Ordinal))
        {
            throw new CronusFlowSchemaException(
                "The module descriptor, schema definition and manifest do not name the same module.",
                "schema_provider_mismatch");
        }

        if (descriptor.SchemaVersion != manifest.SchemaVersion)
        {
            throw new CronusFlowSchemaException(
                $"The manifest for module '{manifest.ModuleName}' targets version {manifest.SchemaVersion}, but the module build expects {descriptor.SchemaVersion}.",
                "schema_version_unsupported");
        }
    }

    private static string ComputeManifestHash(
        string moduleName,
        int schemaVersion,
        IReadOnlyList<CronusFlowSqlServerUpgradeStep> steps)
    {
        var builder = new StringBuilder();
        builder.Append(moduleName).Append('\n').Append(schemaVersion).Append('\n');
        foreach (var step in steps)
        {
            builder.Append(step.FromVersion).Append('>').Append(step.ToVersion)
                .Append(':').Append(step.Id).Append(':').Append(step.Checksum).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }
}
