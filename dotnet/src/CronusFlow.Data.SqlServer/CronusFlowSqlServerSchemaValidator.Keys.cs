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
    private static async Task<CronusFlowSchemaValidation?> ValidateKeysAndIndexesAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var rows = new List<ActualIndexRow>();
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name, i.name, i.is_unique, i.has_filter, i.filter_definition,
                   i.is_primary_key, i.is_unique_constraint, i.is_disabled,
                   c.name, ic.key_ordinal, ic.is_included_column, ic.is_descending_key
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.indexes AS i ON i.object_id = t.object_id
            JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0 AND i.type IN (1, 2);
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new ActualIndexRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture),
                    reader.GetString(8),
                    Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(10), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(11), CultureInfo.InvariantCulture)));
            }
        }

        var actual = rows
            .GroupBy(row => (row.Table, row.Name))
            .Select(group =>
            {
                var first = group.First();
                var keyRows = group.Where(row => !row.IsIncluded).OrderBy(row => row.KeyOrdinal).ToArray();
                return new ActualIndex(
                    first.Table,
                    first.Name,
                    first.IsUnique,
                    first.IsPrimaryKey,
                    first.IsUniqueConstraint,
                    first.IsDisabled,
                    first.HasFilter,
                    first.Filter,
                    keyRows.Select(row => row.Column).ToArray(),
                    keyRows.Select(row => row.IsDescending).ToArray(),
                    group.Where(row => row.IsIncluded).OrderBy(row => row.Column).Select(row => row.Column).ToArray());
            })
            .ToList();
        var used = new HashSet<(string Table, string Name)>();

        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            var primaryKey = entityType.FindPrimaryKey();
            if (primaryKey is not null)
            {
                var columns = primaryKey.Properties.Select(property => property.GetColumnName()).ToArray();
                var match = actual.Where(index =>
                        index.Table == table
                        && index.IsPrimaryKey
                        && !index.IsDisabled
                        && index.Columns.SequenceEqual(columns, StringComparer.Ordinal))
                    .ToArray();
                if (match.Length != 1)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required primary key is missing or changed: {table} ({string.Join(", ", columns)}).");
                }

                used.Add((match[0].Table, match[0].Name));
            }

            foreach (var key in entityType.GetKeys().Where(key => !key.IsPrimaryKey()))
            {
                var columns = key.Properties.Select(property => property.GetColumnName()).ToArray();
                var name = key.GetName();
                var match = actual.Where(index =>
                        index.Table == table
                        && index.IsUnique
                        && index.IsUniqueConstraint
                        && !index.IsPrimaryKey
                        && !index.IsDisabled
                        && !index.HasFilter
                        && index.Columns.SequenceEqual(columns, StringComparer.Ordinal)
                        && (name is null || string.Equals(index.Name, name, StringComparison.Ordinal)))
                    .ToArray();
                if (match.Length != 1)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required unique key is missing or changed: {table} ({string.Join(", ", columns)}).");
                }

                used.Add((match[0].Table, match[0].Name));
            }

            foreach (var index in entityType.GetIndexes())
            {
                var columns = index.Properties.Select(property => property.GetColumnName()).ToArray();
                var name = index.GetDatabaseName();
                var expectedFilter = index.GetFilter();
                var expectedDescending = index.IsDescending?.ToArray() ?? new bool[columns.Length];
                if (expectedDescending.Length == 0)
                {
                    expectedDescending = new bool[columns.Length];
                }

                var match = name is not null
                    ? actual.SingleOrDefault(item => item.Table == table && item.Name == name)
                    : actual.FirstOrDefault(item =>
                        item.Table == table
                        && !used.Contains((item.Table, item.Name))
                        && !item.IsPrimaryKey
                        && !item.IsUniqueConstraint
                        && item.IsUnique == index.IsUnique
                        && item.Columns.SequenceEqual(columns, StringComparer.Ordinal)
                        && (expectedFilter is null ? !item.HasFilter : item.HasFilter));
                if (match is null
                    || match.IsDisabled
                    || match.IsUnique != index.IsUnique
                    || match.IsPrimaryKey
                    || match.Columns.Length != columns.Length
                    || !match.Columns.SequenceEqual(columns, StringComparer.Ordinal)
                    || match.Descending.Length != expectedDescending.Length
                    || !match.Descending.SequenceEqual(expectedDescending)
                    || match.IncludedColumns.Length != 0
                    || (expectedFilter is null) != !match.HasFilter
                    || (expectedFilter is not null && !SqlEquals(match.Filter, expectedFilter)))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required index is missing or changed: {table}.{name ?? string.Join(", ", columns)}.");
                }

                used.Add((match.Table, match.Name));
            }
        }

        var unexpected = actual
            .Where(index => !used.Contains((index.Table, index.Name)))
            .Select(index => $"{index.Table}.{index.Name}")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The schema index set does not match the model (unexpected: {string.Join(", ", unexpected)}).");
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateKeyWidthsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name, i.name, i.type,
                   SUM(CASE WHEN ic.is_included_column = 0 THEN CONVERT(bigint, c.max_length) ELSE 0 END),
                   SUM(CASE WHEN ic.is_included_column = 0 AND c.max_length <= 0 THEN 1 ELSE 0 END),
                   STRING_AGG(
                       CONCAT(c.name, N':', ty.name, N'(', c.max_length, N')'),
                       N', ')
                       WITHIN GROUP (ORDER BY ic.key_ordinal)
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.indexes AS i ON i.object_id = t.object_id
            JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0
              AND i.type IN (1, 2)
              AND ic.is_included_column = 0
            GROUP BY t.name, i.name, i.type;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = reader.GetString(0);
            var index = reader.GetString(1);
            var type = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
            var width = Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture);
            var unbounded = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
            var columns = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
            var limit = type == 1 ? 900 : 1700;
            if (unbounded > 0 || width > limit)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"The SQL Server key width for {table}.{index} is {width} bytes (limit {limit}; columns: {columns}).");
            }
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateForeignKeysAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var rows = new List<(string Table, string Name, string Column, string PrincipalTable, string PrincipalColumn, string DeleteAction, string UpdateAction, bool Disabled, bool NotTrusted, int Ordinal)>();
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT t.name, fk.name, c.name, pt.name, pc.name,
                   fk.delete_referential_action_desc, fk.update_referential_action_desc,
                   fk.is_disabled, fk.is_not_trusted, fkc.constraint_column_id
            FROM sys.foreign_keys AS fk
            JOIN sys.tables AS t ON t.object_id = fk.parent_object_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.tables AS pt ON pt.object_id = fk.referenced_object_id
            JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
            JOIN sys.columns AS c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
            JOIN sys.columns AS pc ON pc.object_id = fkc.referenced_object_id AND pc.column_id = fkc.referenced_column_id
            WHERE s.name = @schema AND t.is_ms_shipped = 0;
            """,
            ("@schema", CronusFlowSqlServerSchemaObjects.SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetString(6), Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture)));
            }
        }

        var actual = rows
            .GroupBy(row => (row.Table, row.Name))
            .Select(group =>
            {
                var first = group.First();
                var ordered = group.OrderBy(row => row.Ordinal).ToArray();
                return new ActualForeignKey(
                    first.Name,
                    first.Table,
                    ordered.Select(row => row.Column).ToArray(),
                    first.PrincipalTable,
                    ordered.Select(row => row.PrincipalColumn).ToArray(),
                    first.DeleteAction,
                    first.UpdateAction,
                    first.Disabled,
                    first.NotTrusted);
            })
            .ToList();
        var expected = new List<ExpectedForeignKey>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var foreignKey in entityType.GetForeignKeys())
            {
                var principalTable = foreignKey.PrincipalEntityType.GetTableName();
                if (principalTable is null)
                {
                    continue;
                }

                expected.Add(new ExpectedForeignKey(
                    foreignKey.GetConstraintName(),
                    table,
                    foreignKey.Properties.Select(property => property.GetColumnName()).ToArray(),
                    principalTable,
                    foreignKey.PrincipalKey.Properties.Select(property => property.GetColumnName()).ToArray(),
                    foreignKey.DeleteBehavior switch
                    {
                        DeleteBehavior.Cascade => "CASCADE",
                        DeleteBehavior.SetNull => "SET_NULL",
                        DeleteBehavior.NoAction or DeleteBehavior.Restrict or DeleteBehavior.ClientSetNull => "NO_ACTION",
                        DeleteBehavior.ClientCascade => "NO_ACTION",
                        _ => "NO_ACTION",
                    }));
            }
        }

        var unmatchedActual = actual.ToList();
        foreach (var item in expected)
        {
            var match = unmatchedActual.FirstOrDefault(actualItem =>
                actualItem.Table == item.Table
                && actualItem.Columns.SequenceEqual(item.Columns, StringComparer.Ordinal)
                && actualItem.PrincipalTable == item.PrincipalTable
                && actualItem.PrincipalColumns.SequenceEqual(item.PrincipalColumns, StringComparer.Ordinal)
                && actualItem.DeleteAction == item.DeleteAction
                && string.Equals(actualItem.UpdateAction, "NO_ACTION", StringComparison.OrdinalIgnoreCase)
                && (item.Name is null || actualItem.Name == item.Name));
            if (match is null || match.Disabled || match.NotTrusted)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"A required foreign key is missing or changed: {item.Table} ({string.Join(", ", item.Columns)}).");
            }

            unmatchedActual.Remove(match);
        }

        if (unmatchedActual.Count > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"Unexpected foreign keys exist: {string.Join(", ", unmatchedActual.Select(item => $"{item.Table}.{item.Name}"))}.");
        }

        return null;
    }
}
