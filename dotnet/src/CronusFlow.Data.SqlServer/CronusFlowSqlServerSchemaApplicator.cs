using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

/// <summary>Applies the shared SQL Server RLS, role, trigger and extension schema objects.</summary>
public static class CronusFlowSqlServerSchemaApplicator
{
    public static async Task ApplySchemaExtensionsAsync(
        CronusFlowModuleDbContext context,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(definition);
        try
        {
            foreach (var statement in definition.ExtensionSql)
            {
                await context.Database.ExecuteSqlRawAsync(statement, cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var trigger in definition.Triggers)
            {
                await context.Database.ExecuteSqlRawAsync(trigger.Sql, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (definition.TenantScoped)
            {
                var tables = CronusFlowSqlServerRoleProvisioning.GetTenantTables(context.Model, definition);
                var missingDirectKey = tables
                    .Where(table => !context.Model.GetEntityTypes()
                        .Where(entityType => string.Equals(
                            entityType.GetTableName(),
                            table,
                            StringComparison.Ordinal))
                        .Any(entityType => entityType.GetProperties().Any(property =>
                            !property.IsNullable
                            && string.Equals(
                                property.GetColumnName(),
                                "organization_id",
                                StringComparison.OrdinalIgnoreCase))))
                    .ToArray();
                if (missingDirectKey.Length > 0)
                {
                    throw new CronusFlowSchemaException(
                        $"Module '{definition.ModuleName}' tables lack a direct non-null organization_id column: "
                        + $"{string.Join(", ", missingDirectKey)}.",
                        "schema_tenant_key_missing");
                }

                await context.Database
                    .ExecuteSqlRawAsync(CronusFlowSqlServerSchemaObjects.PredicateFunctionSql, cancellationToken)
                    .ConfigureAwait(false);
                await context.Database
                    .ExecuteSqlRawAsync(CronusFlowSqlServerSchemaObjects.DropTenantPolicySql, cancellationToken)
                    .ConfigureAwait(false);
                await context.Database
                    .ExecuteSqlRawAsync(
                        CronusFlowSqlServerSchemaObjects.BuildTenantPolicySql(tables),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            await CronusFlowSqlServerRoleProvisioning
                .ApplyAsync(context, definition, includeTablePermissions: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            throw new CronusFlowSchemaException(
                $"Failed to create the SQL Server schema extensions for module '{definition.ModuleName}': {exception.Message}",
                "schema_initialization_failed");
        }
    }
}
