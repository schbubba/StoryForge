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
    private static async Task<CronusFlowSchemaValidation?> ValidateTablesAndColumnsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        var actualTables = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actualTables.Add(reader.GetString(0));
            }
        }

        var expectedTables = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .Select(entityType => entityType.GetTableName()!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
        var expectedSet = expectedTables.ToHashSet(StringComparer.Ordinal);
        var missingTables = expectedTables.Where(table => !actualTables.Contains(table)).ToArray();
        var extraTables = actualTables.Where(table => !expectedSet.Contains(table))
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
        if (missingTables.Length > 0 || extraTables.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The SQL Server table set does not match module '{definition.ModuleName}' "
                + $"(missing: {string.Join(", ", missingTables)}; unexpected: {string.Join(", ", extraTables)}).");
        }

        var actualColumns = new Dictionary<string, ActualColumn>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name, c.name, ty.name, c.max_length, c.precision, c.scale, c.is_nullable,
                   c.collation_name, c.is_computed, c.is_identity, cc.is_persisted, cc.definition
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.columns AS c ON c.object_id = t.object_id
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.computed_columns AS cc
                ON cc.object_id = c.object_id AND cc.column_id = c.column_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var table = reader.GetString(0);
                var column = reader.GetString(1);
                actualColumns[$"{table}.{column}"] = new ActualColumn(
                    table,
                    column,
                    FormatType(
                        reader.GetString(2),
                        Convert.ToInt16(reader.GetValue(3), CultureInfo.InvariantCulture),
                        Convert.ToByte(reader.GetValue(4), CultureInfo.InvariantCulture),
                        Convert.ToByte(reader.GetValue(5), CultureInfo.InvariantCulture)),
                    Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(9), CultureInfo.InvariantCulture),
                    !reader.IsDBNull(10) && Convert.ToBoolean(reader.GetValue(10), CultureInfo.InvariantCulture),
                    reader.IsDBNull(11) ? null : reader.GetString(11));
            }
        }

        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var property in entityType.GetProperties())
            {
                var column = property.GetColumnName();
                if (!actualColumns.TryGetValue($"{table}.{column}", out var actual))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required column is missing: {table}.{column}.");
                }

                var expectedType = NormalizeType(property.GetColumnType());
                if (!string.Equals(actual.Type, expectedType, StringComparison.OrdinalIgnoreCase))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column type is missing or changed: {table}.{column} (expected {expectedType}, actual {actual.Type}).");
                }

                var expectedIdentity = property.ValueGenerated == ValueGenerated.OnAdd
                    && property.GetDefaultValueSql() is null
                    && property.GetComputedColumnSql() is null;
                if (actual.IsIdentity != expectedIdentity)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column identity is missing or changed: {table}.{column}.");
                }

                var computedSql = property.GetComputedColumnSql();
                if (computedSql is not null)
                {
                    if (!actual.IsComputed
                        || !actual.IsPersisted
                        || actual.Definition is null
                        || !SqlEquals(actual.Definition, computedSql))
                    {
                        return CronusFlowSchemaValidation.Fail(
                            $"A required computed column is missing or changed: {table}.{column}.");
                    }
                }
                else if (actual.IsComputed)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A computed column is missing or changed: {table}.{column}.");
                }
                else if (actual.IsNullable != property.IsNullable)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column nullability is missing or changed: {table}.{column}.");
                }

                var underlyingType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (property.ClrType == typeof(string))
                {
                    if (actual.Collation is null)
                    {
                        return CronusFlowSchemaValidation.Fail(
                            $"A required column has no explicit collation: {table}.{column}.");
                    }

                    var expectedCollation = definition.CollationOverrides.TryGetValue(
                        $"{table}.{column}",
                        out var overrideCollation)
                        ? overrideCollation
                        : CronusFlowSqlServerModelCustomizer.BinaryCollation;
                    if (!string.Equals(actual.Collation, expectedCollation, StringComparison.OrdinalIgnoreCase))
                    {
                        return CronusFlowSchemaValidation.Fail(
                            $"A required column has the wrong collation: {table}.{column}.");
                    }
                }
            }
        }

        foreach (var actual in actualColumns.Values)
        {
            var modelProperty = model.GetEntityTypes()
                .Where(entityType => string.Equals(entityType.GetTableName(), actual.Table, StringComparison.Ordinal))
                .SelectMany(entityType => entityType.GetProperties())
                .Any(property => string.Equals(property.GetColumnName(), actual.Column, StringComparison.OrdinalIgnoreCase));
            if (!modelProperty)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"An unexpected column exists: {actual.Table}.{actual.Column}.");
            }
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateDefaultsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name, c.name, dc.definition
            FROM sys.default_constraints AS dc
            JOIN sys.tables AS t ON t.object_id = dc.parent_object_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actual[$"{reader.GetString(0)}.{reader.GetString(1)}"] = reader.GetString(2);
            }
        }

        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var property in entityType.GetProperties())
            {
                var defaultSql = property.GetDefaultValueSql();
                if (defaultSql is null)
                {
                    continue;
                }

                var key = $"{table}.{property.GetColumnName()}";
                expected.Add(key);
                if (!actual.TryGetValue(key, out var actualSql)
                    || !SqlEquals(actualSql, defaultSql))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required default constraint is missing or changed: {table}.{property.GetColumnName()}.");
                }
            }
        }

        var unexpected = actual.Keys
            .Where(key => !expected.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
        if (unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The schema default constraint set does not match the model (unexpected: {string.Join(", ", unexpected)}).");
        }

        return null;
    }
}
