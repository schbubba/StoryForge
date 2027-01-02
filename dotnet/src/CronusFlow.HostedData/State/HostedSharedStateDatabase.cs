using System.Security.Cryptography;
using System.Text;
using CronusFlow.Data.SqlServer;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.State;

/// <summary>
/// Opens bounded SQL Server sessions for shared-state stores. Every session has
/// a transaction and server-set SESSION_CONTEXT, and every mutating operation
/// takes a transaction-owned application lock scoped to its logical key.
/// </summary>
public sealed class HostedSharedStateDatabase
{
    private const string ContextOrganizationId = "hosted-shared-state";
    private const string ContextJobId = "hosted-shared-state";

    private readonly CronusFlowSqlServerTenantPool _pool;

    public HostedSharedStateDatabase(CronusFlowSqlServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Pooling)
        {
            throw new ArgumentException(
                "Hosted shared state requires SQL Server options with pooling enabled.",
                nameof(options));
        }

        var maxConnections = Math.Clamp(options.MaxPoolSize, 1, 100);
        _pool = new CronusFlowSqlServerTenantPool(
            options,
            "hosted-shared-state",
            maxConnections,
            maxConnections,
            acquisitionTimeout: TimeSpan.FromSeconds(10));
    }

    public async Task<CronusFlowSqlServerTenantSession> OpenAsync(
        HostedSharedScope scope,
        CancellationToken cancellationToken = default)
    {
        var verified = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var contextOrganization = verified.IsTrusted
            ? ContextOrganizationId
            : verified.OrganizationId!;
        var tenantScope = CronusFlowSqlServerTenantScope.FromVerifiedJob(
            contextOrganization,
            ContextJobId);
        return await _pool.OpenAsync(tenantScope, clientSuppliedOrganizationId: null, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task AcquireKeyLockAsync(
        CronusFlowSqlServerTenantSession session,
        string table,
        HostedSharedScope scope,
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(scope);
        var resource = BuildResourceName(table, scope, key);
        await using var command = session.Connection.CreateCommand();
        command.Transaction = session.Transaction;
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = @timeout;
            SELECT @result;
            """;
        command.Parameters.AddWithValue("@resource", resource);
        command.Parameters.AddWithValue("@timeout", 10_000);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        var code = Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
        if (code < 0)
        {
            throw new HostedDataException(
                $"The shared-state lock for '{table}' is busy.",
                "shared_state_lock_busy");
        }
    }

    internal static string BuildResourceName(string table, HostedSharedScope scope, string key)
    {
        var bytes = Encoding.UTF8.GetBytes($"{table}|{scope.Kind}|{scope.Id}|{key}");
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return "cfhs:" + hash;
    }

    internal static SqlCommand Command(
        CronusFlowSqlServerTenantSession session,
        string sql)
    {
        var command = session.Connection.CreateCommand();
        command.Transaction = session.Transaction;
        command.CommandText = sql;
        return command;
    }
}
