namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Describes how one module store is protected on SQL Server. Tenant module
/// stores get RLS and the tenant application role; the Platform control-plane
/// store is tenant-isolated by database/role instead and grants only the
/// platform role.
/// </summary>
public sealed class CronusFlowSqlServerSchemaDefinition
{
    public CronusFlowSqlServerSchemaDefinition(
        string moduleName,
        bool tenantScoped,
        IEnumerable<string>? additionalNonTenantTables = null,
        IEnumerable<string>? tenantUnscopedTables = null,
        IEnumerable<CronusFlowSqlServerTrigger>? triggers = null,
        IEnumerable<string>? extensionSql = null,
        IReadOnlyDictionary<string, string>? collationOverrides = null)
    {
        if (string.IsNullOrWhiteSpace(moduleName)
            || moduleName.Length > 64
            || moduleName.Any(char.IsControl))
        {
            throw new ArgumentException("A bounded module name is required.", nameof(moduleName));
        }

        ModuleName = moduleName;
        TenantScoped = tenantScoped;
        AdditionalNonTenantTables = (additionalNonTenantTables ?? [])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
        TenantUnscopedTables = (tenantUnscopedTables ?? [])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
        Triggers = (triggers ?? [])
            .OrderBy(trigger => trigger.Name, StringComparer.Ordinal)
            .ToArray();
        ExtensionSql = (extensionSql ?? [])
            .Where(sql => !string.IsNullOrWhiteSpace(sql))
            .ToArray();
        CollationOverrides = collationOverrides
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public string ModuleName { get; }

    public bool TenantScoped { get; }

    public IReadOnlyList<string> AdditionalNonTenantTables { get; }

    /// <summary>Non-tenant operational tables the tenant role may still use without RLS.</summary>
    public IReadOnlyList<string> TenantUnscopedTables { get; }

    public IReadOnlyList<CronusFlowSqlServerTrigger> Triggers { get; }

    public IReadOnlyList<string> ExtensionSql { get; }

    public IReadOnlyDictionary<string, string> CollationOverrides { get; }

    public IReadOnlyList<string> NonTenantTables =>
        CronusFlowSqlServerSchemaObjects.BaseNonTenantTables
            .Concat(AdditionalNonTenantTables)
            .Concat(TenantUnscopedTables)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<string> DeniedForRuntimeRoles =>
        CronusFlowSqlServerSchemaObjects.BaseNonTenantTables
            .Concat(AdditionalNonTenantTables)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    public string LockResource => $"storyforge_schema_{ModuleName}";
}
