using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData.Export;
using CronusFlow.Platform;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.Providers;

/// <summary>
/// Per-tenant export/restore provider for one SQL Server module store. It reads
/// and stages only tables that carry an organization_id column, excludes
/// secret/credential/runtime-state tables and validates every restored row's
/// tenant before inserting it. The provider accepts a host-owned connection
/// factory so the caller controls SQL credentials and role.
/// </summary>
public sealed class HostedSqlServerModuleExportProvider : IHostedTenantExportProvider
{
    private readonly Func<string, CancellationToken, Task<IHostedProviderSession>> _openSession;
    private readonly IReadOnlyCollection<string>? _includedTables;
    private readonly IReadOnlyCollection<string>? _excludedTables;
    private readonly bool _includeAllTenantTables;

    public HostedSqlServerModuleExportProvider(
        string storeName,
        string schemaVersion,
        Func<SqlConnection> connectionFactory,
        IReadOnlyCollection<string>? includedTables = null,
        IReadOnlyCollection<string>? excludedTables = null,
        bool includeAllTenantTables = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaVersion);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        StoreName = storeName.Trim();
        SchemaVersion = schemaVersion.Trim();
        _openSession = (organizationId, cancellationToken) =>
            HostedProviderSessionFactory.OpenFactoryAsync(connectionFactory, organizationId, cancellationToken);
        (_includedTables, _excludedTables, _includeAllTenantTables) = ValidateTableSelection(
            includedTables,
            excludedTables,
            includeAllTenantTables);
    }

    public HostedSqlServerModuleExportProvider(
        string storeName,
        string schemaVersion,
        CronusFlowSqlServerOptions options,
        int maxPoolConnections = 16,
        int maxPoolConnectionsPerTenant = 4,
        IReadOnlyCollection<string>? includedTables = null,
        IReadOnlyCollection<string>? excludedTables = null,
        bool includeAllTenantTables = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaVersion);
        ArgumentNullException.ThrowIfNull(options);
        StoreName = storeName.Trim();
        SchemaVersion = schemaVersion.Trim();
        var pool = new CronusFlowSqlServerTenantPool(
            options,
            $"module-export-{SanitizeServiceName(StoreName)}",
            maxPoolConnections,
            maxPoolConnectionsPerTenant);
        _openSession = (organizationId, cancellationToken) =>
            HostedProviderSessionFactory.OpenPoolAsync(pool, organizationId, cancellationToken);
        (_includedTables, _excludedTables, _includeAllTenantTables) = ValidateTableSelection(
            includedTables,
            excludedTables,
            includeAllTenantTables);
    }

    private static (
        IReadOnlyCollection<string>? Included,
        IReadOnlyCollection<string>? Excluded,
        bool IncludeAll) ValidateTableSelection(
        IReadOnlyCollection<string>? includedTables,
        IReadOnlyCollection<string>? excludedTables,
        bool includeAllTenantTables)
    {
        var included = includedTables?
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (!includeAllTenantTables && (included is null || included.Length == 0))
        {
            throw new HostedDataException(
                "A hosted module export provider requires an explicit table allowlist.",
                "hosted_export_configuration_invalid");
        }

        var excluded = excludedTables?
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .ToArray();
        return (included, excluded, includeAllTenantTables);
    }

    public string StoreName { get; }

    public string SchemaVersion { get; }

    public async Task<HostedTenantExportStoreSnapshot> ExportAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var orgId = PlatformRules.RequireId(organizationId, nameof(organizationId));
        _ = PlatformRules.RequireId(accountId, nameof(accountId));
        await using var session = await _openSession(orgId, cancellationToken).ConfigureAwait(false);
        var tables = await HostedProviderSql.LoadTenantTablesAsync(
                session.Connection,
                session.Transaction,
                _includeAllTenantTables ? null : _includedTables,
                _excludedTables,
                cancellationToken)
            .ConfigureAwait(false);
        var records = new List<HostedTenantExportRecord>();
        foreach (var table in tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await HostedProviderSql.ReadTenantRecordsAsync(
                    session.Connection,
                    session.Transaction,
                    table,
                    orgId,
                    cancellationToken)
                .ConfigureAwait(false);
            records.AddRange(rows);
        }

        await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        return new HostedTenantExportStoreSnapshot(StoreName, SchemaVersion, records, []);
    }

    public async Task<HostedTenantRestoreTargetInspection> InspectRestoreTargetAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var orgId = PlatformRules.RequireId(organizationId, nameof(organizationId));
        _ = PlatformRules.RequireId(accountId, nameof(accountId));
        await using var session = await _openSession(orgId, cancellationToken).ConfigureAwait(false);
        var tables = await HostedProviderSql.LoadTenantTablesAsync(
                session.Connection,
                session.Transaction,
                _includeAllTenantTables ? null : _includedTables,
                _excludedTables,
                cancellationToken)
            .ConfigureAwait(false);
        var count = await HostedProviderSql.CountTenantRowsAsync(
                session.Connection,
                session.Transaction,
                tables,
                orgId,
                cancellationToken)
            .ConfigureAwait(false);
        await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        return new HostedTenantRestoreTargetInspection(IsEmpty: count == 0, HasPartialContent: count > 0);
    }

    public async Task<IHostedTenantRestoreStaging> StageRestoreAsync(
        HostedTenantExportStoreSnapshot snapshot,
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var orgId = PlatformRules.RequireId(organizationId, nameof(organizationId));
        _ = PlatformRules.RequireId(accountId, nameof(accountId));
        if (!string.Equals(snapshot.StoreName, StoreName, StringComparison.Ordinal)
            || !string.Equals(snapshot.SchemaVersion, SchemaVersion, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The restore snapshot does not match this provider.",
                "restore_provider_mismatch");
        }

        var session = await _openSession(orgId, cancellationToken).ConfigureAwait(false);
        try
        {
            var loadedTables = await HostedProviderSql.LoadTenantTablesAsync(
                    session.Connection,
                    session.Transaction,
                    _includeAllTenantTables ? null : _includedTables,
                    _excludedTables,
                    cancellationToken)
                .ConfigureAwait(false);
            var tables = await HostedProviderSql.OrderTablesForRestoreAsync(
                    session.Connection,
                    session.Transaction,
                    loadedTables,
                    cancellationToken)
                .ConfigureAwait(false);
            var tableByName = tables.ToDictionary(table => table.Name, StringComparer.OrdinalIgnoreCase);
            var recordsByTable = snapshot.Records
                .GroupBy(record => record.RecordType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
            foreach (var name in recordsByTable.Keys)
            {
                if (!tableByName.ContainsKey(name))
                {
                    throw new HostedDataException(
                        $"Exported table '{name}' is not part of provider '{StoreName}'.",
                        "restore_table_unknown");
                }
            }

            foreach (var table in tables)
            {
                if (!recordsByTable.TryGetValue(table.Name, out var records))
                {
                    continue;
                }

                await HostedProviderSql.InsertTenantRecordsAsync(
                        session.Connection,
                        session.Transaction,
                        table,
                        records,
                        orgId,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return new ModuleStaging(
                session,
                tables,
                orgId,
                _openSession);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string SanitizeServiceName(string value)
    {
        var cleaned = new string(value
            .Trim()
            .ToLowerInvariant()
            .Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '-')
            .Take(48)
            .ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "module" : cleaned;
    }

    private sealed class ModuleStaging : IHostedTenantRestoreStaging
    {
        private readonly IHostedProviderSession _session;
        private readonly IReadOnlyList<HostedSqlTable> _tables;
        private readonly string _organizationId;
        private readonly Func<string, CancellationToken, Task<IHostedProviderSession>> _openSession;
        private bool _committed;
        private bool _rolledBack;
        private bool _disposed;

        public ModuleStaging(
            IHostedProviderSession session,
            IReadOnlyList<HostedSqlTable> tables,
            string organizationId,
            Func<string, CancellationToken, Task<IHostedProviderSession>> openSession)
        {
            _session = session;
            _tables = tables;
            _organizationId = organizationId;
            _openSession = openSession;
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (_committed)
            {
                return;
            }

            await _session.CommitAsync(cancellationToken).ConfigureAwait(false);
            _committed = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken)
        {
            if (_rolledBack)
            {
                return;
            }

            _rolledBack = true;
            if (!_committed)
            {
                await _session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            // The target was inspected as empty before the restore. Compensate a
            // committed restore by removing the tenant rows inserted for this store.
            await using var cleanup = await _openSession(_organizationId, cancellationToken).ConfigureAwait(false);
            for (var index = _tables.Count - 1; index >= 0; index--)
            {
                await HostedProviderSql.DeleteTenantRowsAsync(
                        cleanup.Connection,
                        cleanup.Transaction,
                        _tables[index],
                        _organizationId,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            await cleanup.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await _session.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Factory helpers for the module-store providers.</summary>
public static class HostedModuleExportProviders
{
    public static HostedSqlServerModuleExportProvider CreateReporting(
        Func<SqlConnection> connectionFactory) =>
        new(
            "reporting",
            "1",
            connectionFactory,
            HostedModuleTableAllowlists.Reporting);

    public static HostedSqlServerModuleExportProvider CreateWebhooks(
        Func<SqlConnection> connectionFactory) =>
        new(
            "webhooks",
            "1",
            connectionFactory,
            HostedModuleTableAllowlists.Webhooks);

    public static HostedSqlServerModuleExportProvider CreateOrganization(
        Func<SqlConnection> connectionFactory) =>
        new(
            "organization",
            "1",
            connectionFactory,
            HostedModuleTableAllowlists.Organization);

    public static HostedSqlServerModuleExportProvider CreateForModule(
        string moduleName,
        Func<SqlConnection> connectionFactory)
    {
        var normalized = moduleName?.Trim().ToLowerInvariant();
        var schemaVersion = normalized switch
        {
            "calendar" => "2",
            "workforce" or "operations" or "email" or "databases"
                or "reporting" or "organization" or "webhooks" => "1",
            "platform" => throw new HostedDataException(
                "Platform control-plane data is excluded from tenant exports.",
                "export_module_excluded"),
            _ => throw new HostedDataException(
                $"Hosted module '{moduleName}' is not a supported export provider.",
                "export_module_unknown"),
        };
        var allowlist = HostedModuleTableAllowlists.ForModule(normalized!)
            ?? throw new HostedDataException(
                $"Hosted module '{moduleName}' has no tenant table allowlist.",
                "export_module_unknown");
        return new HostedSqlServerModuleExportProvider(
            normalized!,
            schemaVersion,
            connectionFactory,
            allowlist);
    }

    public static IReadOnlyList<IHostedTenantExportProvider> CreateAll(
        Func<string, SqlConnection> connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        // Platform control-plane data stays excluded from tenant exports.
        var names = new[]
        {
            "workforce", "operations", "calendar", "email", "databases",
            "reporting", "organization", "webhooks",
        };
        return names
            .Select(name => (IHostedTenantExportProvider)CreateForModule(
                name,
                () => connectionFactory(name)))
            .ToArray();
    }
}
