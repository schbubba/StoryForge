using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Base optional SQL Server EF Core provider. Module providers supply the
/// provider-specific model customizer and keep connection strings internal to
/// the provider path.
/// </summary>
public abstract class CronusFlowSqlServerProvider : ICronusFlowDbContextProvider
{
    private readonly string _connectionString;

    protected CronusFlowSqlServerProvider(CronusFlowSqlServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _connectionString = options.CreateConnectionString();
    }

    public CronusFlowSqlServerOptions Options { get; }

    public CronusFlowDataProvider Provider => CronusFlowDataProvider.SqlServer;

    internal string CreateConnectionString() => _connectionString;

    public void Configure(
        DbContextOptionsBuilder builder,
        CronusFlowDiagnosticsCollector? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _ = diagnostics;
        builder.UseSqlServer(
            _connectionString,
            sqlServer => sqlServer.CommandTimeout(Options.CommandTimeoutSeconds));
        ConfigureModelCustomizer(builder);
        builder.AddInterceptors(new CronusFlowSqlServerSessionInterceptor());
    }

    protected abstract void ConfigureModelCustomizer(DbContextOptionsBuilder builder);

    internal sealed class CronusFlowSqlServerSessionInterceptor : DbConnectionInterceptor
    {
        private const string SessionSql =
            "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;";

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            if (connection is SqlConnection)
            {
                using var command = connection.CreateCommand();
                command.CommandText = SessionSql;
                command.ExecuteNonQuery();
            }
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (connection is SqlConnection)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = SessionSql;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
