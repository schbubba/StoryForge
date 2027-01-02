using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

internal static class CronusFlowSqlServerRoleProvisioning
{
    public static readonly string[] DeniedDatabasePermissions =
    [
        "ALTER ANY SECURITY POLICY",
        "ALTER ANY ROLE",
        "ALTER ANY SCHEMA",
        "CREATE TABLE",
        "CREATE VIEW",
        "CREATE FUNCTION",
        "CREATE PROCEDURE",
        "CREATE TYPE",
        "CREATE SYNONYM",
        "VIEW DEFINITION",
    ];

    public static readonly string[] OwnerGrantPermissions =
    [
        "ALTER ANY SECURITY POLICY",
        "ALTER ANY ROLE",
        "ALTER ANY SCHEMA",
        "CREATE TABLE",
        "CREATE VIEW",
        "CREATE FUNCTION",
        "CREATE PROCEDURE",
        "CREATE TYPE",
        "CREATE SYNONYM",
        "VIEW DEFINITION",
    ];

    public static readonly string[] TenantTablePermissions = ["SELECT", "INSERT", "UPDATE", "DELETE"];

    public static string EnsureRolesSql => $"""
        IF NOT EXISTS (
            SELECT 1
            FROM sys.database_principals
            WHERE name = N'{CronusFlowSqlServerSchemaObjects.OwnerRoleName}'
              AND type = N'R')
        BEGIN
            EXEC(N'CREATE ROLE [{CronusFlowSqlServerSchemaObjects.OwnerRoleName}];');
        END
        GRANT CONTROL ON SCHEMA::dbo TO [{CronusFlowSqlServerSchemaObjects.OwnerRoleName}]
            WITH GRANT OPTION;
        GRANT {string.Join(", ", OwnerGrantPermissions)}
            TO [{CronusFlowSqlServerSchemaObjects.OwnerRoleName}]
            WITH GRANT OPTION;
        DECLARE @databaseName sysname = DB_NAME();
        DECLARE @controlSql nvarchar(4000) =
            N'GRANT CONTROL ON DATABASE::' + QUOTENAME(@databaseName) + N' TO ['
            + N'{CronusFlowSqlServerSchemaObjects.OwnerRoleName}' + N'] WITH GRANT OPTION;';
        EXEC(@controlSql);
        IF NOT EXISTS (
            SELECT 1
            FROM sys.database_principals
            WHERE name = N'{CronusFlowSqlServerSchemaObjects.TenantRoleName}'
              AND type = N'R')
        BEGIN
            EXEC(N'CREATE ROLE [{CronusFlowSqlServerSchemaObjects.TenantRoleName}];');
        END
        IF NOT EXISTS (
            SELECT 1
            FROM sys.database_principals
            WHERE name = N'{CronusFlowSqlServerSchemaObjects.PlatformRoleName}'
              AND type = N'R')
        BEGIN
            EXEC(N'CREATE ROLE [{CronusFlowSqlServerSchemaObjects.PlatformRoleName}];');
        END
        """;

    public static string[] GetTenantTables(IModel model, CronusFlowSqlServerSchemaDefinition definition)
    {
        if (!definition.TenantScoped)
        {
            return [];
        }

        var nonTenant = definition.NonTenantTables.ToHashSet(StringComparer.Ordinal);
        return model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .Where(entityType => !nonTenant.Contains(entityType.GetTableName()!))
            .Select(entityType => entityType.GetTableName()!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
    }

    public static string[] GetPlatformTables(IModel model, CronusFlowSqlServerSchemaDefinition definition)
    {
        if (definition.TenantScoped)
        {
            return [];
        }

        var nonTenant = definition.NonTenantTables.ToHashSet(StringComparer.Ordinal);
        return model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .Where(entityType => !nonTenant.Contains(entityType.GetTableName()!))
            .Select(entityType => entityType.GetTableName()!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
    }

    public static string BuildPermissionsSql(IModel model, CronusFlowSqlServerSchemaDefinition definition)
    {
        var builder = new StringBuilder();
        var tenantTables = GetTenantTables(model, definition);
        var platformTables = GetPlatformTables(model, definition);
        foreach (var table in tenantTables)
        {
            builder.AppendLine(
                $"GRANT {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{CronusFlowSqlServerSchemaObjects.TenantRoleName}];");
            builder.AppendLine(
                $"DENY {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{CronusFlowSqlServerSchemaObjects.PlatformRoleName}];");
        }

        foreach (var table in platformTables)
        {
            builder.AppendLine(
                $"GRANT {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{CronusFlowSqlServerSchemaObjects.PlatformRoleName}];");
            builder.AppendLine(
                $"DENY {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{CronusFlowSqlServerSchemaObjects.TenantRoleName}];");
        }

        foreach (var table in definition.TenantUnscopedTables)
        {
            builder.AppendLine(
                $"GRANT {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{CronusFlowSqlServerSchemaObjects.TenantRoleName}];");
            builder.AppendLine(
                $"DENY {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{CronusFlowSqlServerSchemaObjects.PlatformRoleName}];");
        }

        foreach (var role in new[]
                 {
                     CronusFlowSqlServerSchemaObjects.TenantRoleName,
                     CronusFlowSqlServerSchemaObjects.PlatformRoleName,
                 })
        {
            foreach (var table in definition.DeniedForRuntimeRoles.OrderBy(table => table, StringComparer.Ordinal))
            {
                builder.AppendLine(
                    $"DENY {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] TO [{role}];");
            }

            builder.AppendLine(
                $"DENY {string.Join(", ", DeniedDatabasePermissions)} TO [{role}];");
            builder.AppendLine($"DENY ALTER ON SCHEMA::dbo TO [{role}];");
        }

        return builder.ToString();
    }

    public static async Task<bool> IsOwnerOrMigrationAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT CASE
                WHEN COALESCE(IS_MEMBER(N'{CronusFlowSqlServerSchemaObjects.OwnerRoleName}'), 0) = 1
                  OR COALESCE(IS_MEMBER(N'db_owner'), 0) = 1
                  OR COALESCE(IS_SRVROLEMEMBER(N'sysadmin'), 0) = 1
                THEN 1
                ELSE 0
            END;
            """;
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null
            && Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1;
    }

    public static async Task ApplyAsync(
        DbContext context,
        CronusFlowSqlServerSchemaDefinition definition,
        bool includeTablePermissions,
        CancellationToken cancellationToken)
    {
        await context.Database
            .ExecuteSqlRawAsync(EnsureRolesSql, cancellationToken)
            .ConfigureAwait(false);
        if (!includeTablePermissions)
        {
            return;
        }

        await context.Database
            .ExecuteSqlRawAsync(BuildPermissionsSql(context.Model, definition), cancellationToken)
            .ConfigureAwait(false);
    }
}
