using System.Text.Json.Nodes;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;
using CronusFlow.RawStore.SqlServer;

namespace CronusFlow.HostedData.Providers;

/// <summary>
/// Per-tenant export/restore provider for the hosted SQL Server raw store. It
/// uses the existing raw-store tenant scope/session contract and lifecycle
/// catalog, includes only export-approved tables, and carries referenced file
/// content through the hosted object-storage adapter.
/// </summary>
public sealed class HostedRawStoreExportProvider : IHostedTenantExportProvider
{
    public const string ProviderStoreName = "raw-store";

    private readonly RawStoreSqlServerOptions _options;
    private readonly IHostedObjectStorage? _storage;

    public HostedRawStoreExportProvider(
        RawStoreSqlServerOptions options,
        IHostedObjectStorage? storage = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _storage = storage;
    }

    public string StoreName => ProviderStoreName;

    public string SchemaVersion => "1";

    public async Task<HostedTenantExportStoreSnapshot> ExportAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var account = PlatformRules.RequireId(accountId, nameof(accountId));
        var org = PlatformRules.RequireId(organizationId, nameof(organizationId));
        await using var session = await HostedProviderSessionFactory
            .OpenRawStoreAsync(_options, org, cancellationToken)
            .ConfigureAwait(false);
        var tables = await LoadRawTablesAsync(session, cancellationToken).ConfigureAwait(false);
        var records = new List<HostedTenantExportRecord>();
        foreach (var table in tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await HostedProviderSql.ReadTenantRecordsAsync(
                    session.Connection,
                    session.Transaction,
                    table,
                    org,
                    cancellationToken)
                .ConfigureAwait(false);
            records.AddRange(rows);
        }

        var objects = new List<HostedTenantExportObject>();
        if (_storage is not null)
        {
            objects.AddRange(await ReadReferencedObjectsAsync(
                    account,
                    org,
                    records,
                    cancellationToken)
                .ConfigureAwait(false));
        }
        else if (records.Any(record =>
                     record.RecordType is "project_artifacts" or "project_uploads"
                     && RecordHasPath(record)))
        {
            throw new HostedDataException(
                "The raw-store export references file content but no hosted object storage is configured.",
                "export_object_storage_missing");
        }

        await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        return new HostedTenantExportStoreSnapshot(StoreName, SchemaVersion, records, objects);
    }

    public async Task<HostedTenantRestoreTargetInspection> InspectRestoreTargetAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        _ = PlatformRules.RequireId(accountId, nameof(accountId));
        var org = PlatformRules.RequireId(organizationId, nameof(organizationId));
        await using var session = await HostedProviderSessionFactory
            .OpenRawStoreAsync(_options, org, cancellationToken)
            .ConfigureAwait(false);
        var tables = await LoadRawTablesAsync(session, cancellationToken).ConfigureAwait(false);
        var count = await HostedProviderSql.CountTenantRowsAsync(
                session.Connection,
                session.Transaction,
                tables,
                org,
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
        _ = PlatformRules.RequireId(accountId, nameof(accountId));
        var org = PlatformRules.RequireId(organizationId, nameof(organizationId));
        if (!string.Equals(snapshot.StoreName, StoreName, StringComparison.Ordinal)
            || !string.Equals(snapshot.SchemaVersion, SchemaVersion, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The restore snapshot does not match the raw-store provider.",
                "restore_provider_mismatch");
        }

        var session = await HostedProviderSessionFactory
            .OpenRawStoreAsync(_options, org, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var tables = await LoadRawTablesAsync(session, cancellationToken).ConfigureAwait(false);
            var byName = tables.ToDictionary(table => table.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var group in snapshot.Records.GroupBy(
                         record => record.RecordType,
                         StringComparer.OrdinalIgnoreCase))
            {
                if (!byName.TryGetValue(group.Key, out var table))
                {
                    throw new HostedDataException(
                        $"Exported raw-store table '{group.Key}' is excluded or unknown.",
                        "restore_table_unknown");
                }

                await HostedProviderSql.InsertTenantRecordsAsync(
                        session.Connection,
                        session.Transaction,
                        table,
                        group.ToArray(),
                        org,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var included = tables.Select(table => table.Name).ToArray();
            var deleteOrder = RawStoreLifecycleCatalog.TablesInPurgeOrder(included)
                .Select(name => byName[name])
                .ToArray();
            return new RawStoreStaging(
                session,
                _options,
                deleteOrder,
                org);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<IReadOnlyList<HostedSqlTable>> LoadRawTablesAsync(
        IHostedProviderSession session,
        CancellationToken cancellationToken)
    {
        var included = RawStoreLifecycleCatalog.TenantTables
            .Where(RawStoreLifecycleCatalog.IsExportIncluded)
            .ToArray();
        var order = RawStoreLifecycleCatalog.TablesInPurgeOrder(included).Reverse().ToArray();
        var tables = await HostedProviderSql.LoadNamedTablesAsync(
                session.Connection,
                session.Transaction,
                order,
                cancellationToken)
            .ConfigureAwait(false);
        if (tables.Count != order.Length)
        {
            throw new HostedDataException(
                "The raw-store SQL Server schema is incomplete for export.",
                "export_schema_incomplete");
        }

        if (tables.Any(table => !table.HasOrganizationId))
        {
            throw new HostedDataException(
                "A raw-store export table has no organization scope column.",
                "export_schema_unscoped");
        }

        return tables;
    }

    private async Task<List<HostedTenantExportObject>> ReadReferencedObjectsAsync(
        string accountId,
        string organizationId,
        IReadOnlyList<HostedTenantExportRecord> records,
        CancellationToken cancellationToken)
    {
        var scope = new ObjectStorageScope(accountId, organizationId);
        var paths = records
            .Where(record => record.RecordType is "project_artifacts" or "project_uploads")
            .Select(record => TryGetPath(record.PayloadJson))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var objects = new List<HostedTenantExportObject>(paths.Length);
        foreach (var relativeKey in paths)
        {
            var read = await _storage!
                .GetAsync(scope, relativeKey, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new HostedDataException(
                    $"Referenced raw-store object '{relativeKey}' is missing from object storage.",
                    "export_object_missing");
            objects.Add(new HostedTenantExportObject(
                relativeKey,
                read.Info.ContentType,
                read.Content,
                ObjectStorageRetentionClass.Temporary));
        }

        return objects;
    }

    private static bool RecordHasPath(HostedTenantExportRecord record) =>
        !string.IsNullOrWhiteSpace(TryGetPath(record.PayloadJson));

    private static string? TryGetPath(string payloadJson)
    {
        try
        {
            return JsonNode.Parse(payloadJson) is JsonObject row
                && row["relative_path"] is JsonValue value
                && value.TryGetValue<string>(out var path)
                ? path
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private sealed class RawStoreStaging : IHostedTenantRestoreStaging
    {
        private readonly IHostedProviderSession _session;
        private readonly RawStoreSqlServerOptions _options;
        private readonly IReadOnlyList<HostedSqlTable> _deleteOrder;
        private readonly string _organizationId;
        private bool _committed;
        private bool _rolledBack;
        private bool _disposed;

        public RawStoreStaging(
            IHostedProviderSession session,
            RawStoreSqlServerOptions options,
            IReadOnlyList<HostedSqlTable> deleteOrder,
            string organizationId)
        {
            _session = session;
            _options = options;
            _deleteOrder = deleteOrder;
            _organizationId = organizationId;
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

            // Raw-store target was inspected as empty, so compensation deletes
            // only the rows this restore inserted, in child-first purge order.
            await using var cleanup = await HostedProviderSessionFactory
                .OpenRawStoreAsync(_options, _organizationId, cancellationToken)
                .ConfigureAwait(false);
            foreach (var table in _deleteOrder)
            {
                await HostedProviderSql.DeleteTenantRowsAsync(
                        cleanup.Connection,
                        cleanup.Transaction,
                        table,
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
