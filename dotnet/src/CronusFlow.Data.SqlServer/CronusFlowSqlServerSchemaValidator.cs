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
    public static async Task<CronusFlowSchemaValidation> ValidateAsync(
        CronusFlowModuleDbContext context,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(definition);
        try
        {
            var model = context.GetService<IDesignTimeModel>().Model;
            var connection = (SqlConnection)context.Database.GetDbConnection();
            var shouldClose = connection.State != ConnectionState.Open;
            if (shouldClose)
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var transaction = context.Database.CurrentTransaction?.GetDbTransaction() as SqlTransaction;
                return await ValidateCoreAsync(model, connection, transaction, definition, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (shouldClose)
                {
                    connection.Close();
                }
            }
        }
        catch (SqlException exception)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The database schema could not be read: {exception.Message}");
        }
    }

    private static async Task<CronusFlowSchemaValidation> ValidateCoreAsync(
        IModel model,
        SqlConnection connection,
        SqlTransaction? transaction,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        if (!await CronusFlowSqlServerRoleProvisioning
                .IsOwnerOrMigrationAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false))
        {
            return CronusFlowSchemaValidation.Fail(
                $"Only the owner/migration role can validate the {definition.ModuleName} SQL Server schema.");
        }

        var identifierFailure = ValidateIdentifierLimits(model, definition);
        if (identifierFailure is not null)
        {
            return identifierFailure;
        }

        var accessPathFailure = ValidateOrganizationLeadingAccessPaths(model, definition);
        if (accessPathFailure is not null)
        {
            return accessPathFailure;
        }

        var tableFailure = await ValidateTablesAndColumnsAsync(
                connection, transaction, model, definition, cancellationToken)
            .ConfigureAwait(false);
        if (tableFailure is not null)
        {
            return tableFailure;
        }

        var defaultFailure = await ValidateDefaultsAsync(
                connection, transaction, model, cancellationToken)
            .ConfigureAwait(false);
        if (defaultFailure is not null)
        {
            return defaultFailure;
        }

        var keyFailure = await ValidateKeysAndIndexesAsync(
                connection, transaction, model, cancellationToken)
            .ConfigureAwait(false);
        if (keyFailure is not null)
        {
            return keyFailure;
        }

        var keyWidthFailure = await ValidateKeyWidthsAsync(connection, transaction, cancellationToken)
            .ConfigureAwait(false);
        if (keyWidthFailure is not null)
        {
            return keyWidthFailure;
        }

        var foreignKeyFailure = await ValidateForeignKeysAsync(
                connection, transaction, model, cancellationToken)
            .ConfigureAwait(false);
        if (foreignKeyFailure is not null)
        {
            return foreignKeyFailure;
        }

        var checkFailure = await ValidateCheckConstraintsAsync(
                connection, transaction, model, cancellationToken)
            .ConfigureAwait(false);
        if (checkFailure is not null)
        {
            return checkFailure;
        }

        var triggerFailure = await ValidateTriggersAsync(
                connection, transaction, definition, cancellationToken)
            .ConfigureAwait(false);
        if (triggerFailure is not null)
        {
            return triggerFailure;
        }

        var rlsFailure = await ValidateRowLevelSecurityAsync(
                connection, transaction, model, definition, cancellationToken)
            .ConfigureAwait(false);
        if (rlsFailure is not null)
        {
            return rlsFailure;
        }

        return await ValidateRolePermissionsAsync(
                connection, transaction, model, definition, cancellationToken)
            .ConfigureAwait(false);
    }

    private static CronusFlowSchemaValidation? ValidateIdentifierLimits(
        IModel model,
        CronusFlowSqlServerSchemaDefinition definition)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            if (table.Length > 128)
            {
                return CronusFlowSchemaValidation.Fail("A required table name exceeds 128 characters.");
            }

            foreach (var property in entityType.GetProperties())
            {
                if (property.GetColumnName().Length > 128)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required column name exceeds 128 characters: {table}.{property.GetColumnName()}.");
                }
            }

            foreach (var index in entityType.GetIndexes())
            {
                var name = index.GetDatabaseName();
                if (name is { Length: > 128 })
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required index name exceeds 128 characters: {table}.{name}.");
                }
            }

            foreach (var check in entityType.GetCheckConstraints())
            {
                if (check.Name is { Length: > 128 })
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required check constraint name exceeds 128 characters: {table}.{check.Name}.");
                }
            }
        }

        if (definition.Triggers.Any(trigger => trigger.Name.Length > 128))
        {
            return CronusFlowSchemaValidation.Fail("A required trigger name exceeds 128 characters.");
        }

        return null;
    }

    private static CronusFlowSchemaValidation? ValidateOrganizationLeadingAccessPaths(
        IModel model,
        CronusFlowSqlServerSchemaDefinition definition)
    {
        foreach (var table in CronusFlowSqlServerRoleProvisioning
                     .GetTenantTables(model, definition)
                     .OrderBy(table => table, StringComparer.Ordinal))
        {
            var hasOrganizationLeadingPath = model.GetEntityTypes()
                .Where(entityType => string.Equals(entityType.GetTableName(), table, StringComparison.Ordinal))
                .Any(entityType =>
                    entityType.GetKeys().Any(key => IsOrganizationLeading(key.Properties))
                    || entityType.GetIndexes().Any(index => IsOrganizationLeading(index.Properties)));
            if (!hasOrganizationLeadingPath)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"Tenant table '{table}' lacks an organization-leading key or index access path.");
            }
        }

        return null;
    }

    private static bool IsOrganizationLeading(IReadOnlyList<IReadOnlyProperty> properties) =>
        properties.Count > 0
        && string.Equals(
            properties[0].GetColumnName(),
            "organization_id",
            StringComparison.OrdinalIgnoreCase);

    private static SqlCommand CreateCommand(
        SqlConnection connection,
        SqlTransaction? transaction,
        string commandText,
        params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private sealed record ActualColumn(
        string Table,
        string Column,
        string Type,
        bool IsNullable,
        string? Collation,
        bool IsComputed,
        bool IsIdentity,
        bool IsPersisted,
        string? Definition);

    private sealed record ActualIndexRow(
        string Table,
        string Name,
        bool IsUnique,
        bool HasFilter,
        string? Filter,
        bool IsPrimaryKey,
        bool IsUniqueConstraint,
        bool IsDisabled,
        string Column,
        int KeyOrdinal,
        bool IsIncluded,
        bool IsDescending);

    private sealed record ActualIndex(
        string Table,
        string Name,
        bool IsUnique,
        bool IsPrimaryKey,
        bool IsUniqueConstraint,
        bool IsDisabled,
        bool HasFilter,
        string? Filter,
        string[] Columns,
        bool[] Descending,
        string[] IncludedColumns);

    private sealed record ActualForeignKey(
        string Name,
        string Table,
        string[] Columns,
        string PrincipalTable,
        string[] PrincipalColumns,
        string DeleteAction,
        string UpdateAction,
        bool Disabled,
        bool NotTrusted);

    private sealed record ExpectedForeignKey(
        string? Name,
        string Table,
        string[] Columns,
        string PrincipalTable,
        string[] PrincipalColumns,
        string DeleteAction);
}
