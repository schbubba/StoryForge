using System.Text;

namespace CronusFlow.Data.SqlServer;

public sealed record CronusFlowSqlServerTrigger(string Name, string Table, string Sql);

/// <summary>Shared SQL Server schema object names and generated RLS objects.</summary>
public static class CronusFlowSqlServerSchemaObjects
{
    public const string PredicateFunctionName = "fn_cronusflow_tenant_predicate";
    public const string TenantPolicyName = "TenantIsolationPolicy";
    public const string OwnerRoleName = "storyforge_module_owner";
    public const string TenantRoleName = "storyforge_tenant_app";
    public const string PlatformRoleName = "storyforge_platform";
    public const string SchemaTableName = "storyforge_schema";
    public const string SchemaName = "dbo";
    public const string BinaryCollation = "Latin1_General_100_BIN2";

    public static readonly string[] BaseNonTenantTables = [SchemaTableName];

    public static readonly string PredicateFunctionSql = $"""
        CREATE OR ALTER FUNCTION dbo.{PredicateFunctionName}
            (@organization_id nvarchar(450))
        RETURNS TABLE
        WITH SCHEMABINDING
        AS
        RETURN (
            SELECT 1 AS [allowed]
            WHERE @organization_id IS NOT NULL
              AND @organization_id COLLATE {BinaryCollation} <> N''
              AND @organization_id COLLATE {BinaryCollation}
                  = CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(450))
        );
        """;

    public static readonly string DropTenantPolicySql = $"""
        IF OBJECT_ID(N'dbo.{TenantPolicyName}', N'SP') IS NOT NULL
            DROP SECURITY POLICY dbo.{TenantPolicyName};
        """;

    public static string BuildTenantPolicySql(IReadOnlyList<string> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (tables.Count == 0)
        {
            return DropTenantPolicySql;
        }

        var builder = new StringBuilder();
        builder.AppendLine($"CREATE SECURITY POLICY dbo.{TenantPolicyName}");
        var definitions = new List<string>();
        foreach (var table in tables.OrderBy(table => table, StringComparer.Ordinal))
        {
            definitions.Add(
                $"ADD FILTER PREDICATE dbo.{PredicateFunctionName}([organization_id]) ON dbo.[{table}]");
            definitions.Add(
                $"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}([organization_id]) ON dbo.[{table}] AFTER INSERT");
            definitions.Add(
                $"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}([organization_id]) ON dbo.[{table}] AFTER UPDATE");
        }

        builder.AppendLine("    " + string.Join(",\n    ", definitions));
        builder.AppendLine("    WITH (STATE = ON);");
        return builder.ToString();
    }
}
