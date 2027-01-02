using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

public static class CronusFlowSqlServerSchemaRunner
{
    public const int LockTimeoutMilliseconds = 10_000;

    public static Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        CancellationToken cancellationToken) =>
        InitializeAsync(options, descriptor, definition, manifest, LockTimeoutMilliseconds, cancellationToken);

    internal static async Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CronusFlowSqlServerSchemaManifest manifest,
        int lockTimeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(manifest);
        CronusFlowSqlServerSchemaManifest.ValidateCompatibility(descriptor, definition, manifest);

        await using var lockConnection = new SqlConnection(options.CreateConnectionString());
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        IDisposable lockHandle = await AcquireLockAsync(
                lockConnection,
                definition.LockResource,
                lockTimeoutMilliseconds,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            if (!await CronusFlowSqlServerRoleProvisioning
                    .IsOwnerOrMigrationAsync(lockConnection, null, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new CronusFlowSchemaException(
                    $"Only the owner/migration role can initialize or migrate the {definition.ModuleName} SQL Server schema.",
                    "schema_permission_denied");
            }

            using var context = descriptor.CreateContext(string.Empty);
            return await CronusFlowModuleSchemaInitializer
                .InitializeAsync(descriptor, context, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            lockHandle.Dispose();
        }
    }

    public static async Task ProvisionRolesAsync(
        CronusFlowSqlServerOptions options,
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(definition);
        await using var lockConnection = new SqlConnection(options.CreateConnectionString());
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var lockHandle = await AcquireLockAsync(
                lockConnection,
                definition.LockResource,
                LockTimeoutMilliseconds,
                cancellationToken)
            .ConfigureAwait(false);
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
                    $"Only the owner/migration role can provision the {definition.ModuleName} SQL Server roles.",
                    "schema_permission_denied");
            }

            await CronusFlowSqlServerRoleProvisioning
                .ApplyAsync(context, definition, includeTablePermissions: true, cancellationToken)
                .ConfigureAwait(false);
            if (definition.TenantScoped)
            {
                await context.Database
                    .ExecuteSqlRawAsync(CronusFlowSqlServerSchemaObjects.PredicateFunctionSql, cancellationToken)
                    .ConfigureAwait(false);
                await context.Database
                    .ExecuteSqlRawAsync(CronusFlowSqlServerSchemaObjects.DropTenantPolicySql, cancellationToken)
                    .ConfigureAwait(false);
                await context.Database
                    .ExecuteSqlRawAsync(
                        CronusFlowSqlServerSchemaObjects.BuildTenantPolicySql(
                            CronusFlowSqlServerRoleProvisioning.GetTenantTables(context.Model, definition)),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    internal static async Task<IDisposable> AcquireLockAsync(
        SqlConnection connection,
        string resource,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Session',
                @LockTimeout = @timeout;
            SELECT @result;
            """,
            connection);
        command.Parameters.AddWithValue("@resource", resource);
        command.Parameters.AddWithValue("@timeout", timeoutMilliseconds);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        var code = Convert.ToInt32(result, CultureInfo.InvariantCulture);
        if (code < 0)
        {
            throw new CronusFlowSchemaException(
                $"Could not acquire the SQL Server schema lock '{resource}' (result {code}).",
                "schema_lock_busy");
        }

        return new AppLockHandle(connection, resource);
    }

    private sealed class AppLockHandle : IDisposable
    {
        private readonly SqlConnection _connection;
        private readonly string _resource;
        private bool _disposed;

        public AppLockHandle(SqlConnection connection, string resource)
        {
            _connection = connection;
            _resource = resource;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                using var command = new SqlCommand(
                    "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';",
                    _connection);
                command.Parameters.AddWithValue("@resource", _resource);
                command.ExecuteNonQuery();
            }
            catch (SqlException)
            {
                // The lock is released with the session connection.
            }
            catch (InvalidOperationException)
            {
                // The connection may already be closed.
            }
        }
    }
}
