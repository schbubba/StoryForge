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
    private static async Task<CronusFlowSchemaValidation?> ValidateCheckConstraintsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<(string Table, string Name), (string Definition, bool Disabled, bool NotTrusted)>();
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name, cc.name, cc.definition, cc.is_disabled, cc.is_not_trusted
            FROM sys.check_constraints AS cc
            JOIN sys.tables AS t ON t.object_id = cc.parent_object_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actual[(reader.GetString(0), reader.GetString(1))] = (
                    reader.GetString(2),
                    Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture));
            }
        }

        var expected = new HashSet<(string Table, string Name)>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var check in entityType.GetCheckConstraints())
            {
                var name = check.Name;
                if (name is null)
                {
                    continue;
                }

                expected.Add((table, name));
                if (!actual.TryGetValue((table, name), out var value)
                    || value.Disabled
                    || value.NotTrusted
                    || !SqlEquals(value.Definition, check.Sql))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required check constraint is missing or changed: {table}.{name}.");
                }
            }
        }

        if (actual.Keys.Any(key => !expected.Contains(key)))
        {
            return CronusFlowSchemaValidation.Fail(
                "The schema check constraint set does not match the model.");
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateTriggersAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<string, (bool Disabled, string? Definition)>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT tr.name, tr.is_disabled, m.definition
            FROM sys.triggers AS tr
            JOIN sys.tables AS t ON t.object_id = tr.parent_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            LEFT JOIN sys.sql_modules AS m ON m.object_id = tr.object_id
            WHERE tr.parent_class = 1 AND s.name = @schema AND t.is_ms_shipped = 0;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actual[reader.GetString(0)] = (
                    Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.IsDBNull(2) ? null : reader.GetString(2));
            }
        }

        foreach (var trigger in definition.Triggers)
        {
            if (!actual.TryGetValue(trigger.Name, out var found))
            {
                return CronusFlowSchemaValidation.Fail(
                    $"A required trigger is missing: {trigger.Name}.");
            }

            if (found.Disabled)
            {
                return CronusFlowSchemaValidation.Fail($"A required trigger is disabled: {trigger.Name}.");
            }

            if (found.Definition is null
                || !RoutineDefinitionEquals(found.Definition, trigger.Sql, "TRIGGER"))
            {
                return CronusFlowSchemaValidation.Fail(
                    $"A required trigger definition is changed: {trigger.Name}.");
            }
        }

        var expectedNames = definition.Triggers.Select(trigger => trigger.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unexpected = actual.Keys.Where(name => !expectedNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"Unexpected triggers exist: {string.Join(", ", unexpected)}.");
        }

        return null;
    }
}
