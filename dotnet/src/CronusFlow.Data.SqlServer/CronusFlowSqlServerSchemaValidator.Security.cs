using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

public static partial class CronusFlowSqlServerSchemaValidator
{
    private static async Task<CronusFlowSchemaValidation?> ValidateRowLevelSecurityAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        var hasPolicy = false;
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT is_enabled
            FROM sys.security_policies
            WHERE name = @name AND SCHEMA_NAME(schema_id) = @schema;
            """,
            ("@name", CronusFlowSqlServerSchemaObjects.TenantPolicyName),
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            hasPolicy = result is not null;
            if (hasPolicy && (!Convert.ToBoolean(result, CultureInfo.InvariantCulture)
                    || !definition.TenantScoped))
            {
                return CronusFlowSchemaValidation.Fail(
                    "The tenant isolation security policy is disabled or not expected for this store.");
            }
        }

        if (!definition.TenantScoped)
        {
            return null;
        }

        var functionMatches = false;
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT CASE WHEN m.is_schema_bound = 1 THEN 1 ELSE 0 END, m.definition
            FROM sys.objects AS o
            JOIN sys.sql_modules AS m ON m.object_id = o.object_id
            WHERE o.name = @name AND SCHEMA_NAME(o.schema_id) = @schema AND o.type IN ('IF', 'TF');
            """,
            ("@name", CronusFlowSqlServerSchemaObjects.PredicateFunctionName),
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var isSchemaBound = !reader.IsDBNull(0)
                    && Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture) == 1;
                var definitionSql = reader.IsDBNull(1) ? null : reader.GetString(1);
                functionMatches = isSchemaBound
                    && definitionSql is not null
                    && RoutineDefinitionEquals(
                        definitionSql,
                        CronusFlowSqlServerSchemaObjects.PredicateFunctionSql,
                        "FUNCTION");
            }
        }

        if (!functionMatches)
        {
            return CronusFlowSchemaValidation.Fail(
                "The required schema-bound tenant predicate function is missing or changed.");
        }

        if (!hasPolicy)
        {
            return CronusFlowSchemaValidation.Fail(
                "The required tenant isolation security policy is missing or disabled.");
        }

        var actualPredicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT OBJECT_NAME(spr.target_object_id),
                   spr.predicate_type_desc,
                   spr.operation_desc,
                   spr.predicate_definition
            FROM sys.security_predicates AS spr
            JOIN sys.security_policies AS sp ON sp.object_id = spr.object_id
            WHERE sp.name = @name AND SCHEMA_NAME(sp.schema_id) = @schema;
            """,
            ("@name", CronusFlowSqlServerSchemaObjects.TenantPolicyName),
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var table = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var type = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var operation = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                var predicate = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                if (!TenantPredicateEquals(predicate))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The tenant isolation policy predicate is changed: {table}.");
                }

                actualPredicates.Add(PredicateKey(table, type, operation));
            }
        }

        var tenantTables = CronusFlowSqlServerRoleProvisioning.GetTenantTables(model, definition);
        var missingDirectKey = new List<string>();
        foreach (var table in tenantTables)
        {
            var hasDirectKey = model.GetEntityTypes()
                .Where(entityType => string.Equals(entityType.GetTableName(), table, StringComparison.Ordinal))
                .Any(entityType => entityType.GetProperties().Any(property =>
                    !property.IsNullable
                    && string.Equals(property.GetColumnName(), "organization_id", StringComparison.OrdinalIgnoreCase)));
            if (!hasDirectKey)
            {
                missingDirectKey.Add(table);
            }
        }

        if (missingDirectKey.Count > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"Tenant tables lack a direct non-null organization_id column: {string.Join(", ", missingDirectKey.OrderBy(item => item, StringComparer.Ordinal))}.");
        }

        var expectedPredicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tenantTables)
        {
            expectedPredicates.Add(PredicateKey(table, "FILTER", string.Empty));
            expectedPredicates.Add(PredicateKey(table, "BLOCK", "AFTER INSERT"));
            expectedPredicates.Add(PredicateKey(table, "BLOCK", "AFTER UPDATE"));
        }

        var missing = expectedPredicates.Except(actualPredicates, StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var unexpected = actualPredicates.Except(expectedPredicates, StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (missing.Length > 0 || unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                "The tenant isolation policy predicates do not match the model "
                + $"(missing: {string.Join(", ", missing)}; unexpected: {string.Join(", ", unexpected)}).");
        }

        return null;
    }
}
