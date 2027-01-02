using System.Data;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

public sealed record CronusFlowSqlServerUpgradeSnapshot(
    string Reference,
    string DatabaseName);

public interface ICronusFlowSqlServerUpgradeSnapshotProvider
{
    Task<CronusFlowSqlServerUpgradeSnapshot> CreateAsync(
        CronusFlowSqlServerOptions options,
        string moduleName,
        CancellationToken cancellationToken);

    Task RestoreAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowSqlServerUpgradeSnapshot snapshot,
        CancellationToken cancellationToken);
}

/// <summary>Creates a pre-change database backup as the upgrade restore point.</summary>
public sealed class CronusFlowSqlServerBackupSnapshotProvider : ICronusFlowSqlServerUpgradeSnapshotProvider
{
    public async Task<CronusFlowSqlServerUpgradeSnapshot> CreateAsync(
        CronusFlowSqlServerOptions options,
        string moduleName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var database = QuoteIdentifier(options.Database);
        await using var connection = new SqlConnection(options.CreateConnectionString("master"));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        string physicalPath;
        await using (var locate = connection.CreateCommand())
        {
            locate.CommandText = """
                SELECT TOP (1) physical_name
                FROM sys.master_files
                WHERE database_id = DB_ID(@database) AND type = 0;
                """;
            locate.Parameters.AddWithValue("@database", options.Database);
            physicalPath = (string?)await locate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new CronusFlowSchemaException(
                    "The SQL Server database file for the upgrade snapshot was not found.",
                    "schema_snapshot_failed");
        }

        var separatorIndex = physicalPath.LastIndexOfAny(['/', '\\']);
        if (separatorIndex <= 0)
        {
            throw new CronusFlowSchemaException(
                "The SQL Server database directory for the upgrade snapshot was not found.",
                "schema_snapshot_failed");
        }

        var fileName = $"cronusflow_snap_{CronusFlowSqlServerBackupSnapshotProvider.SafeName(moduleName)}_{Guid.NewGuid():N}.bak";
        var path = physicalPath[..(separatorIndex + 1)] + fileName;
        await using (var backup = connection.CreateCommand())
        {
            backup.CommandText = $"""
                BACKUP DATABASE [{database}]
                TO DISK = @path
                WITH COPY_ONLY, INIT, CHECKSUM;
                """;
            backup.Parameters.AddWithValue("@path", path);
            backup.CommandTimeout = Math.Max(options.CommandTimeoutSeconds, 120);
            await backup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return new CronusFlowSqlServerUpgradeSnapshot(path, options.Database);
    }

    public async Task RestoreAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowSqlServerUpgradeSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        var database = QuoteIdentifier(options.Database);
        await using var connection = new SqlConnection(options.CreateConnectionString("master"));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var singleUser = connection.CreateCommand())
            {
                singleUser.CommandText =
                    $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;";
                await singleUser.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var restore = connection.CreateCommand())
            {
                restore.CommandText =
                    $"RESTORE DATABASE [{database}] FROM DISK = @path WITH REPLACE;";
                restore.Parameters.AddWithValue("@path", snapshot.Reference);
                restore.CommandTimeout = Math.Max(options.CommandTimeoutSeconds, 120);
                await restore.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                await using var multiUser = connection.CreateCommand();
                multiUser.CommandText = $"ALTER DATABASE [{database}] SET MULTI_USER;";
                await multiUser.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (SqlException)
            {
            }
        }
    }

    private static string QuoteIdentifier(string value) => value.Replace("]", "]]", StringComparison.Ordinal);

    private static string SafeName(string value)
    {
        var chars = value.Select(character =>
            char.IsAsciiLetterOrDigit(character) ? character : '_').ToArray();
        return new string(chars);
    }
}

public sealed record CronusFlowSqlServerUpgradeResult(
    string ModuleName,
    int FromVersion,
    int ToVersion,
    string ManifestHash,
    string SnapshotReference,
    IReadOnlyList<string> AppliedStepIds,
    IReadOnlyList<string> AppliedStepChecksums,
    CronusFlowSchemaValidation Validation,
    long ElapsedMs,
    bool Upgraded);

public static class CronusFlowSqlServerSchemaUpgradeRunner
{
    public static async Task<CronusFlowSqlServerUpgradeResult> UpgradeAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        ICronusFlowSqlServerUpgradeSnapshotProvider snapshotProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshotProvider);
        CronusFlowSqlServerSchemaManifest.ValidateCompatibility(descriptor, definition, manifest);
        var started = Stopwatch.StartNew();
        await using var lockConnection = new SqlConnection(options.CreateConnectionString());
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var lockHandle = await CronusFlowSqlServerSchemaRunner.AcquireLockAsync(
                lockConnection,
                definition.LockResource,
                CronusFlowSqlServerSchemaRunner.LockTimeoutMilliseconds,
                cancellationToken)
            .ConfigureAwait(false);
        if (!await CronusFlowSqlServerRoleProvisioning
                .IsOwnerOrMigrationAsync(lockConnection, null, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new CronusFlowSchemaException(
                $"Only the owner/migration role can upgrade the {definition.ModuleName} SQL Server schema.",
                "schema_permission_denied");
        }

        using var context = descriptor.CreateContext(string.Empty);
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await ReadStateAsync(context, definition.ModuleName, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(state.Provider, "sqlserver", StringComparison.Ordinal))
            {
                throw new CronusFlowSchemaException(
                    $"Module '{definition.ModuleName}' was initialized with provider '{state.Provider}' but this build uses 'sqlserver'.",
                    "schema_provider_mismatch");
            }

            if (state.SchemaVersion > manifest.SchemaVersion)
            {
                throw new CronusFlowSchemaException(
                    $"The schema for module '{definition.ModuleName}' is version {state.SchemaVersion}, newer than this build supports ({manifest.SchemaVersion}).",
                    "schema_version_newer");
            }

            if (state.SchemaVersion == manifest.SchemaVersion)
            {
                var currentValidation = await descriptor.ValidateSchemaAsync(context, cancellationToken)
                    .ConfigureAwait(false);
                if (!currentValidation.Valid)
                {
                    throw new CronusFlowSchemaException(
                        $"The schema for module '{definition.ModuleName}' failed compatibility validation: {currentValidation.Reason ?? "required objects are missing."}",
                        "schema_invalid");
                }

                return new CronusFlowSqlServerUpgradeResult(
                    definition.ModuleName,
                    state.SchemaVersion,
                    manifest.SchemaVersion,
                    manifest.ManifestHash,
                    string.Empty,
                    [],
                    [],
                    currentValidation,
                    started.ElapsedMilliseconds,
                    Upgraded: false);
            }

            var path = manifest.GetUpgradePath(state.SchemaVersion);
            var snapshot = await snapshotProvider.CreateAsync(options, definition.ModuleName, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            try
            {
                var sqlTransaction = (SqlTransaction)transaction.GetDbTransaction();
                foreach (var step in path)
                {
                    await using var command = context.Database.GetDbConnection().CreateCommand();
                    command.Transaction = sqlTransaction;
                    command.CommandText = step.Sql;
                    command.CommandTimeout = options.CommandTimeoutSeconds;
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE storyforge_schema SET schema_version = {manifest.SchemaVersion} WHERE module_name = {definition.ModuleName}",
                        cancellationToken)
                    .ConfigureAwait(false);
                var validation = await descriptor.ValidateSchemaAsync(context, cancellationToken)
                    .ConfigureAwait(false);
                if (!validation.Valid)
                {
                    throw new CronusFlowSchemaException(
                        $"The upgraded schema for module '{definition.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                        "schema_invalid");
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new CronusFlowSqlServerUpgradeResult(
                    definition.ModuleName,
                    state.SchemaVersion,
                    manifest.SchemaVersion,
                    manifest.ManifestHash,
                    snapshot.Reference,
                    path.Select(step => step.Id).ToArray(),
                    path.Select(step => step.Checksum).ToArray(),
                    validation,
                    started.ElapsedMilliseconds,
                    Upgraded: true);
            }
            catch (OperationCanceledException)
            {
                await TryRollbackAsync(transaction).ConfigureAwait(false);
                throw;
            }
            catch (CronusFlowSchemaException)
            {
                await TryRollbackAsync(transaction).ConfigureAwait(false);
                throw;
            }
            catch (Exception exception)
            {
                await TryRollbackAsync(transaction).ConfigureAwait(false);
                throw new CronusFlowSchemaException(
                    $"Schema upgrade failed for module '{definition.ModuleName}': {exception.Message}",
                    "schema_upgrade_failed");
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public static async Task ValidateStartupAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        CronusFlowSqlServerSchemaManifest.ValidateCompatibility(descriptor, definition, manifest);
        using var context = descriptor.CreateContext(string.Empty);
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (SqlConnection)context.Database.GetDbConnection();
            if (!await CronusFlowSqlServerRoleProvisioning
                    .IsOwnerOrMigrationAsync(connection, null, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new CronusFlowSchemaException(
                    "Only the owner/migration role can run the schema startup version gate.",
                    "schema_permission_denied");
            }

            var state = await ReadStateAsync(context, definition.ModuleName, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(state.Provider, "sqlserver", StringComparison.Ordinal))
            {
                throw new CronusFlowSchemaException(
                    $"Module '{definition.ModuleName}' uses provider '{state.Provider}' but this build expects 'sqlserver'.",
                    "schema_provider_mismatch");
            }

            if (state.SchemaVersion > manifest.SchemaVersion)
            {
                throw new CronusFlowSchemaException(
                    $"The schema for module '{definition.ModuleName}' is version {state.SchemaVersion}, newer than this build supports ({manifest.SchemaVersion}).",
                    "schema_version_newer");
            }

            if (state.SchemaVersion < manifest.SchemaVersion)
            {
                throw new CronusFlowSchemaException(
                    $"The schema for module '{definition.ModuleName}' is version {state.SchemaVersion}, but this build requires version {manifest.SchemaVersion}. Apply the approved schema upgrade first.",
                    "schema_version_unsupported");
            }

            var validation = await descriptor.ValidateSchemaAsync(context, cancellationToken)
                .ConfigureAwait(false);
            if (!validation.Valid)
            {
                throw new CronusFlowSchemaException(
                    $"The schema for module '{definition.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                    "schema_invalid");
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task<(int SchemaVersion, string Provider)> ReadStateAsync(
        DbContext context,
        string moduleName,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText =
                "SELECT schema_version, provider FROM storyforge_schema WHERE module_name = @module;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@module";
            parameter.Value = moduleName;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new CronusFlowSchemaException(
                    $"The database for module '{moduleName}' has no schema version record and is not recognized.",
                    "schema_unrecognized");
            }

            return (
                Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                reader.GetString(1));
        }
        catch (CronusFlowSchemaException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException)
        {
            throw new CronusFlowSchemaException(
                $"The database for module '{moduleName}' has no schema version record and is not recognized; existing data was not changed.",
                "schema_unrecognized");
        }
    }

    private static async Task TryRollbackAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Transaction may already be rolled back or the connection may be broken.
        }
    }
}
