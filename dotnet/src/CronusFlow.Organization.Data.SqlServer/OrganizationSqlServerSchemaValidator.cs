using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;
using CronusFlow.Data.SqlServer;

namespace CronusFlow.Organization.Data.SqlServer;

internal static partial class OrganizationSqlServerSchemaValidator
{
    private const string SchemaName = "dbo";

    internal static async Task<CronusFlowSchemaValidation> ValidateAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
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
                return await ValidateCoreAsync(model, connection, transaction, cancellationToken)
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
        CancellationToken cancellationToken)
    {
        if (!await OrganizationSqlServerRoleProvisioning
                .IsOwnerOrMigrationAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false))
        {
            return CronusFlowSchemaValidation.Fail(
                "Only the owner/migration role can validate the Organization SQL Server schema.");
        }

        var identifierFailure = ValidateIdentifierLimits(model);
        if (identifierFailure is not null)
        {
            return identifierFailure;
        }

        var tableFailure = await ValidateTablesAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (tableFailure is not null)
        {
            return tableFailure;
        }

        var columnFailure = await ValidateColumnsAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (columnFailure is not null)
        {
            return columnFailure;
        }

        var defaultFailure = await ValidateDefaultConstraintsAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (defaultFailure is not null)
        {
            return defaultFailure;
        }

        var keyFailure = await ValidateKeysAndIndexesAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (keyFailure is not null)
        {
            return keyFailure;
        }

        var keyWidthFailure = await ValidateKeyWidthsAsync(
                connection,
                transaction,
                cancellationToken)
            .ConfigureAwait(false);
        if (keyWidthFailure is not null)
        {
            return keyWidthFailure;
        }

        var foreignKeyFailure = await ValidateForeignKeysAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (foreignKeyFailure is not null)
        {
            return foreignKeyFailure;
        }

        var checkFailure = await ValidateCheckConstraintsAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (checkFailure is not null)
        {
            return checkFailure;
        }

        var triggerFailure = await ValidateTriggersAsync(
                connection,
                transaction,
                cancellationToken)
            .ConfigureAwait(false);
        if (triggerFailure is not null)
        {
            return triggerFailure;
        }

        var rlsValidation = await ValidateRowLevelSecurityAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
        if (!rlsValidation.Valid)
        {
            return rlsValidation;
        }

        return await ValidateRolePermissionsAsync(
                connection,
                transaction,
                model,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static CronusFlowSchemaValidation? ValidateIdentifierLimits(IModel model)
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
                var column = property.GetColumnName();
                if (column.Length > 128)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required column name exceeds 128 characters: {table}.{column}.");
                }
            }

            foreach (var index in entityType.GetIndexes())
            {
                var name = index.GetDatabaseName();
                if (name is not null && name.Length > 128)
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

        foreach (var trigger in OrganizationSqlServerSchemaObjects.Triggers)
        {
            if (trigger.Name.Length > 128)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"A required trigger name exceeds 128 characters: {trigger.Name}.");
            }
        }

        if (OrganizationSqlServerSchemaObjects.PredicateFunctionName.Length > 128
            || OrganizationSqlServerSchemaObjects.TenantPolicyName.Length > 128)
        {
            return CronusFlowSchemaValidation.Fail("A required RLS object name exceeds 128 characters.");
        }

        return null;
    }

    private static string NormalizeType(string type) =>
        Regex.Replace(type, @"\s+", string.Empty).ToLowerInvariant();

    private static string FormatType(string name, short maxLength, byte precision, byte scale)
    {
        var lower = name.ToLowerInvariant();
        if (lower is "nvarchar" or "nchar")
        {
            return maxLength == -1 ? $"{lower}(max)" : $"{lower}({maxLength / 2})";
        }

        if (lower is "varchar" or "char" or "varbinary" or "binary")
        {
            return maxLength == -1 ? $"{lower}(max)" : $"{lower}({maxLength})";
        }

        if (lower is "decimal" or "numeric")
        {
            return $"{lower}({precision},{scale})";
        }

        return lower;
    }

    private static bool FilterEquals(string? actual, string expected) =>
        CronusFlowSqlServerSqlExpression.AreEquivalent(actual, expected);

    private static bool SqlEquals(string? actual, string expected) =>
        CronusFlowSqlServerSqlExpression.AreEquivalent(actual, expected);

    private static bool TriggerDefinitionEquals(string actual, string expected) =>
        string.Equals(
            NormalizeRoutineDefinition(actual, "TRIGGER"),
            NormalizeRoutineDefinition(expected, "TRIGGER"),
            StringComparison.Ordinal);

    private static bool FunctionDefinitionEquals(string actual, string expected) =>
        string.Equals(
            NormalizeRoutineDefinition(actual, "FUNCTION"),
            NormalizeRoutineDefinition(expected, "FUNCTION"),
            StringComparison.Ordinal);

    private static string NormalizeRoutineDefinition(string sql, string keyword)
    {
        var lines = sql.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim());
        var normalized = string.Join("\n", lines).Trim();
        return Regex.Replace(
            normalized,
            $"^CREATE\\s+(?:OR\\s+ALTER\\s+)?{keyword}",
            $"CREATE {keyword}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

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
        string Type,
        bool IsIdentity,
        long? IdentitySeed,
        long? IdentityIncrement,
        string? Collation,
        bool IsNullable,
        bool IsComputed,
        bool IsPersisted,
        string? Definition);

    private sealed record ActualIndex(
        string Table,
        string Name,
        bool IsUnique,
        bool HasFilter,
        bool IsPrimaryKey,
        bool IsUniqueConstraint,
        bool IsDisabled,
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
        bool IsDisabled,
        bool IsNotTrusted);

    private sealed record ExpectedForeignKey(
        string? Name,
        string Table,
        string[] Columns,
        string PrincipalTable,
        string[] PrincipalColumns,
        string DeleteAction);
}
