using Microsoft.Data.SqlClient;

namespace CronusFlow.Data.SqlServer;

public sealed class CronusFlowSqlServerPoolException : Exception
{
    public CronusFlowSqlServerPoolException(string message, string code)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// Bounded application data-source pool with server-side tenant context set
/// inside each transaction and cleared on commit, rollback, exception,
/// cancellation and disposal with a non-cancelled token.
/// </summary>
public sealed class CronusFlowSqlServerTenantPool
{
    private readonly CronusFlowSqlServerOptions _options;
    private readonly SemaphoreSlim _serviceGate;
    private readonly object _tenantSync = new();
    private readonly Dictionary<string, TenantGate> _tenantGates = new(StringComparer.Ordinal);
    private readonly TimeSpan _acquisitionTimeout;

    public CronusFlowSqlServerTenantPool(
        CronusFlowSqlServerOptions options,
        string serviceName,
        int maxConnections,
        int maxConnectionsPerTenant,
        TimeSpan? acquisitionTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Pooling)
        {
            throw new ArgumentException(
                "The tenant pool requires a SQL Server options instance with pooling enabled.",
                nameof(options));
        }

        if (string.IsNullOrWhiteSpace(serviceName) || serviceName.Length > 64 || serviceName.Any(char.IsControl))
        {
            throw new ArgumentException("A bounded pool service name is required.", nameof(serviceName));
        }

        if (maxConnections is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConnections));
        }

        if (maxConnectionsPerTenant is < 1 || maxConnectionsPerTenant > maxConnections)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConnectionsPerTenant));
        }

        var timeout = acquisitionTimeout ?? TimeSpan.FromSeconds(5);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(nameof(acquisitionTimeout));
        }

        _options = options;
        ServiceName = serviceName;
        MaxConnections = maxConnections;
        MaxConnectionsPerTenant = maxConnectionsPerTenant;
        _acquisitionTimeout = timeout;
        _serviceGate = new SemaphoreSlim(maxConnections, maxConnections);
    }

    public string ServiceName { get; }

    public int MaxConnections { get; }

    public int MaxConnectionsPerTenant { get; }

    public async Task<CronusFlowSqlServerTenantSession> OpenAsync(
        CronusFlowSqlServerTenantScope? verifiedScope,
        string? clientSuppliedOrganizationId,
        CancellationToken cancellationToken = default)
    {
        var scope = CronusFlowSqlServerTenantScope.RequireVerified(
            verifiedScope,
            clientSuppliedOrganizationId);
        if (!await _serviceGate.WaitAsync(_acquisitionTimeout, cancellationToken).ConfigureAwait(false))
        {
            throw new CronusFlowSqlServerPoolException(
                $"The '{ServiceName}' SQL Server pool is at its connection cap.",
                "connection_pool_exhausted");
        }

        var tenantGate = AcquireTenantGate(scope.OrganizationId);
        var tenantAcquired = false;
        SqlConnection? connection = null;
        SqlTransaction? transaction = null;
        try
        {
            tenantAcquired = await tenantGate.Semaphore
                .WaitAsync(_acquisitionTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (!tenantAcquired)
            {
                throw new CronusFlowSqlServerPoolException(
                    $"The SQL Server tenant connection cap for '{ServiceName}' is reached.",
                    "tenant_connection_cap");
            }

            connection = new SqlConnection(_options.CreateConnectionString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await CronusFlowSqlServerTenantContext.SetAsync(
                    connection,
                    scope,
                    cancellationToken,
                    transaction)
                .ConfigureAwait(false);
            return new CronusFlowSqlServerTenantSession(
                this,
                scope,
                connection,
                transaction,
                tenantGate);
        }
        catch
        {
            if (transaction is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                }
                catch (SqlException)
                {
                }

                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            if (connection is not null)
            {
                await ClearIgnoringErrorsAsync(connection).ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            if (tenantAcquired)
            {
                tenantGate.Semaphore.Release();
            }

            ReleaseTenantGate(scope.OrganizationId, tenantGate);
            _serviceGate.Release();
            throw;
        }
    }

    private TenantGate AcquireTenantGate(string organizationId)
    {
        lock (_tenantSync)
        {
            if (!_tenantGates.TryGetValue(organizationId, out var gate))
            {
                gate = new TenantGate(MaxConnectionsPerTenant);
                _tenantGates.Add(organizationId, gate);
            }

            gate.References++;
            return gate;
        }
    }

    private void ReleaseTenantGate(string organizationId, TenantGate gate)
    {
        lock (_tenantSync)
        {
            gate.References--;
            if (gate.References == 0)
            {
                _tenantGates.Remove(organizationId);
                gate.Semaphore.Dispose();
            }
        }
    }

    private void Release(string organizationId, TenantGate gate)
    {
        gate.Semaphore.Release();
        ReleaseTenantGate(organizationId, gate);
        _serviceGate.Release();
    }

    private static async Task ClearIgnoringErrorsAsync(SqlConnection connection)
    {
        try
        {
            if (connection.State == System.Data.ConnectionState.Open)
            {
                await CronusFlowSqlServerTenantContext.ClearAsync(connection, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (SqlException)
        {
            SqlConnection.ClearPool(connection);
        }
        catch (InvalidOperationException)
        {
            SqlConnection.ClearPool(connection);
        }
    }

    internal sealed class TenantGate
    {
        public TenantGate(int maxConcurrency)
        {
            Semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        }

        public SemaphoreSlim Semaphore { get; }

        public int References { get; set; }
    }

    internal sealed class SessionRelease
    {
        private readonly CronusFlowSqlServerTenantPool _pool;
        private readonly string _organizationId;
        private readonly TenantGate _tenantGate;
        private int _released;

        public SessionRelease(
            CronusFlowSqlServerTenantPool pool,
            string organizationId,
            TenantGate tenantGate)
        {
            _pool = pool;
            _organizationId = organizationId;
            _tenantGate = tenantGate;
        }

        public void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _pool.Release(_organizationId, _tenantGate);
            }
        }
    }
}

public sealed class CronusFlowSqlServerTenantSession : IAsyncDisposable
{
    private readonly CronusFlowSqlServerTenantPool.SessionRelease _release;
    private readonly SqlConnection _connection;
    private readonly SqlTransaction _transaction;
    private bool _finished;
    private int _disposed;

    internal CronusFlowSqlServerTenantSession(
        CronusFlowSqlServerTenantPool pool,
        CronusFlowSqlServerTenantScope scope,
        SqlConnection connection,
        SqlTransaction transaction,
        CronusFlowSqlServerTenantPool.TenantGate tenantGate)
    {
        Scope = scope;
        _connection = connection;
        _transaction = transaction;
        _release = new CronusFlowSqlServerTenantPool.SessionRelease(
            pool,
            scope.OrganizationId,
            tenantGate);
    }

    public CronusFlowSqlServerTenantScope Scope { get; }

    public SqlConnection Connection => _connection;

    public SqlTransaction Transaction => _transaction;

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        _finished = true;
        await ReleaseCoreAsync().ConfigureAwait(false);
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        _finished = true;
        await ReleaseCoreAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (!_finished)
            {
                try
                {
                    await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                }
                catch (SqlException)
                {
                }
            }
        }
        finally
        {
            await ReleaseCoreAsync().ConfigureAwait(false);
        }
    }

    private async Task ReleaseCoreAsync()
    {
        try
        {
            try
            {
                if (_connection.State == System.Data.ConnectionState.Open)
                {
                    await CronusFlowSqlServerTenantContext.ClearAsync(_connection, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            catch (SqlException)
            {
                SqlConnection.ClearPool(_connection);
            }
            catch (InvalidOperationException)
            {
                SqlConnection.ClearPool(_connection);
            }

            await _transaction.DisposeAsync().ConfigureAwait(false);
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _release.Release();
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0 || _finished)
        {
            throw new ObjectDisposedException(nameof(CronusFlowSqlServerTenantSession));
        }
    }
}
