using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData.Export;
using CronusFlow.Platform;
using CronusFlow.RawStore.SqlServer;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.Providers;

internal interface IHostedProviderSession : IAsyncDisposable
{
    SqlConnection Connection { get; }

    SqlTransaction? Transaction { get; }

    Task CommitAsync(CancellationToken cancellationToken);

    Task RollbackAsync(CancellationToken cancellationToken);
}

internal static class HostedProviderSessionFactory
{
    public static async Task<IHostedProviderSession> OpenFactoryAsync(
        Func<SqlConnection> connectionFactory,
        string organizationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        var scope = CronusFlowSqlServerTenantScope.FromVerifiedJob(
            PlatformRules.RequireId(organizationId, nameof(organizationId)),
            "hosted-tenant-export");
        var connection = connectionFactory()
            ?? throw new HostedDataException(
                "The hosted provider connection factory returned no connection.",
                "provider_connection_missing");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        SqlTransaction? transaction = null;
        try
        {
            transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await CronusFlowSqlServerTenantContext.SetAsync(
                    connection,
                    scope,
                    cancellationToken,
                    transaction)
                .ConfigureAwait(false);
            return new FactorySession(connection, transaction);
        }
        catch
        {
            if (transaction is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (SqlException)
                {
                }

                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static async Task<IHostedProviderSession> OpenPoolAsync(
        CronusFlowSqlServerTenantPool pool,
        string organizationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pool);
        var scope = CronusFlowSqlServerTenantScope.FromVerifiedJob(
            PlatformRules.RequireId(organizationId, nameof(organizationId)),
            "hosted-tenant-export");
        var session = await pool
            .OpenAsync(scope, clientSuppliedOrganizationId: null, cancellationToken)
            .ConfigureAwait(false);
        return new PoolSession(session);
    }

    public static async Task<IHostedProviderSession> OpenRawStoreAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var scope = RawStoreTenantScope.FromPlatformScope(
            new PlatformModuleScope("raw-store-export", PlatformRules.RequireId(organizationId, nameof(organizationId))));
        var session = await RawStoreScopedSession
            .OpenAsync(options, scope, cancellationToken)
            .ConfigureAwait(false);
        return new RawStoreSession(session);
    }

    private sealed class FactorySession : IHostedProviderSession
    {
        private readonly SqlTransaction _transaction;
        private bool _finished;
        private bool _disposed;

        public FactorySession(SqlConnection connection, SqlTransaction transaction)
        {
            Connection = connection;
            _transaction = transaction;
        }

        public SqlConnection Connection { get; }

        public SqlTransaction? Transaction => _transaction;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (_finished)
            {
                return;
            }

            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _finished = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken)
        {
            if (_finished)
            {
                return;
            }

            try
            {
                await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _finished = true;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (!_finished)
                {
                    try
                    {
                        await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (SqlException)
                    {
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
            finally
            {
                await _transaction.DisposeAsync().ConfigureAwait(false);
                try
                {
                    if (Connection.State == System.Data.ConnectionState.Open)
                    {
                        await CronusFlowSqlServerTenantContext.ClearAsync(Connection, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }
                catch (SqlException)
                {
                    SqlConnection.ClearPool(Connection);
                }
                catch (InvalidOperationException)
                {
                    SqlConnection.ClearPool(Connection);
                }

                await Connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed class PoolSession : IHostedProviderSession
    {
        private readonly CronusFlowSqlServerTenantSession _session;
        private bool _finished;

        public PoolSession(CronusFlowSqlServerTenantSession session)
        {
            _session = session;
        }

        public SqlConnection Connection => _session.Connection;

        public SqlTransaction? Transaction => _session.Transaction;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (_finished)
            {
                return;
            }

            await _session.CommitAsync(cancellationToken).ConfigureAwait(false);
            _finished = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken)
        {
            if (_finished)
            {
                return;
            }

            try
            {
                await _session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _finished = true;
            }
        }

        public ValueTask DisposeAsync() => _session.DisposeAsync();
    }

    private sealed class RawStoreSession : IHostedProviderSession
    {
        private readonly RawStoreScopedSession _session;
        private bool _finished;

        public RawStoreSession(RawStoreScopedSession session)
        {
            _session = session;
        }

        public SqlConnection Connection => _session.Connection;

        public SqlTransaction? Transaction => _session.Transaction;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (_finished)
            {
                return;
            }

            await _session.CommitAsync(cancellationToken).ConfigureAwait(false);
            _finished = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken)
        {
            if (_finished)
            {
                return;
            }

            try
            {
                await _session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _finished = true;
            }
        }

        public ValueTask DisposeAsync() => _session.DisposeAsync();
    }
}

internal sealed record HostedSqlColumn(
    string Name,
    string TypeName,
    int MaxLength,
    int Precision,
    int Scale,
    bool IsNullable,
    bool IsComputed,
    bool IsIdentity);

internal sealed class HostedSqlTable
{
    public HostedSqlTable(string name, IReadOnlyList<HostedSqlColumn> columns, IReadOnlyList<string> keyColumns)
    {
        Name = name;
        Columns = columns;
        KeyColumns = keyColumns;
    }

    public string Name { get; }

    public IReadOnlyList<HostedSqlColumn> Columns { get; }

    public IReadOnlyList<string> KeyColumns { get; }

    public bool HasOrganizationId => Columns.Any(column =>
        string.Equals(column.Name, "organization_id", StringComparison.OrdinalIgnoreCase));
}

internal static class HostedProviderSql
{
    private static readonly string[] SensitiveTableMarkers =
    [
        "secret",
        "credential",
        "password",
        "passwd",
        "token",
        "vault",
        "oauth",
        "session",
        "idempotency",
        "lease",
        "lock",
        "outbox",
        "merge_state",
        "runtime_admission",
        "rate_limit",
    ];

    public static string Quote(string identifier) =>
        "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    public static bool IsExcludedTableName(string tableName, IReadOnlyCollection<string>? excludedTables = null)
    {
        if (excludedTables is not null
            && excludedTables.Any(item => string.Equals(item, tableName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var normalized = tableName.Trim().ToLowerInvariant();
        return SensitiveTableMarkers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal));
    }

    public static async Task<List<HostedSqlTable>> LoadTenantTablesAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IReadOnlyCollection<string>? includedTables,
        IReadOnlyCollection<string>? excludedTables,
        CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                SELECT t.name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = N'dbo'
                  AND EXISTS (
                      SELECT 1 FROM sys.columns AS c
                      WHERE c.object_id = t.object_id
                        AND c.name = N'organization_id')
                ORDER BY t.name;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                names.Add(reader.GetString(0));
            }
        }

        var tables = new List<HostedSqlTable>();
        foreach (var name in names)
        {
            if (includedTables is not null
                && !includedTables.Any(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (IsExcludedTableName(name, excludedTables))
            {
                continue;
            }

            var table = await LoadTableAsync(connection, transaction, name, cancellationToken)
                .ConfigureAwait(false);
            if (table is not null)
            {
                tables.Add(table);
            }
        }

        return tables;
    }

    public static async Task<List<HostedSqlTable>> LoadNamedTablesAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IReadOnlyList<string> orderedNames,
        CancellationToken cancellationToken)
    {
        var tables = new List<HostedSqlTable>();
        foreach (var name in orderedNames)
        {
            var table = await LoadTableAsync(connection, transaction, name, cancellationToken)
                .ConfigureAwait(false);
            if (table is not null)
            {
                tables.Add(table);
            }
        }

        return tables;
    }

    private static async Task<HostedSqlTable?> LoadTableAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string tableName,
        CancellationToken cancellationToken)
    {
        var columns = new List<HostedSqlColumn>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                SELECT c.name, ty.name, c.max_length, c.precision, c.scale,
                       c.is_nullable, c.is_computed, c.is_identity
                FROM sys.columns AS c
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE c.object_id = OBJECT_ID(@full_name)
                ORDER BY c.column_id;
                """;
            command.Parameters.AddWithValue("@full_name", "dbo." + Quote(tableName));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                columns.Add(new HostedSqlColumn(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt16(2),
                    reader.GetByte(3),
                    reader.GetByte(4),
                    reader.GetBoolean(5),
                    reader.GetBoolean(6),
                    reader.GetBoolean(7)));
            }
        }

        if (columns.Count == 0)
        {
            return null;
        }

        var keyColumns = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                SELECT c.name
                FROM sys.indexes AS i
                JOIN sys.index_columns AS ic
                  ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns AS c
                  ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE i.object_id = OBJECT_ID(@full_name)
                  AND i.is_primary_key = 1
                ORDER BY ic.key_ordinal;
                """;
            command.Parameters.AddWithValue("@full_name", "dbo." + Quote(tableName));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                keyColumns.Add(reader.GetString(0));
            }
        }

        if (keyColumns.Count == 0)
        {
            keyColumns.Add(columns[0].Name);
        }

        return new HostedSqlTable(tableName, columns, keyColumns);
    }

    /// <summary>
    /// Orders restore tables so referenced (parent) tables are inserted before
    /// tables that reference them. A foreign-key cycle between included tables
    /// fails closed because staged single-pass inserts cannot satisfy it safely.
    /// </summary>
    public static async Task<List<HostedSqlTable>> OrderTablesForRestoreAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IReadOnlyList<HostedSqlTable> tables,
        CancellationToken cancellationToken)
    {
        if (tables.Count <= 1)
        {
            return tables.ToList();
        }

        var byName = tables.ToDictionary(table => table.Name, StringComparer.OrdinalIgnoreCase);
        var children = byName.Keys.ToDictionary(
            name => name,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        var indegree = byName.Keys.ToDictionary(
            name => name,
            _ => 0,
            StringComparer.OrdinalIgnoreCase);

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                SELECT parent_table.name, referenced_table.name
                FROM sys.foreign_keys AS fk
                JOIN sys.tables AS parent_table ON parent_table.object_id = fk.parent_object_id
                JOIN sys.tables AS referenced_table ON referenced_table.object_id = fk.referenced_object_id
                JOIN sys.schemas AS parent_schema ON parent_schema.schema_id = parent_table.schema_id
                JOIN sys.schemas AS referenced_schema ON referenced_schema.schema_id = referenced_table.schema_id
                WHERE parent_schema.name = N'dbo' AND referenced_schema.name = N'dbo';
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var child = reader.GetString(0);
                var parent = reader.GetString(1);
                if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase)
                    || !byName.ContainsKey(child)
                    || !byName.ContainsKey(parent))
                {
                    continue;
                }

                if (children[parent].Add(child))
                {
                    indegree[child]++;
                }
            }
        }

        var ready = new SortedSet<string>(
            indegree.Where(pair => pair.Value == 0).Select(pair => pair.Key),
            StringComparer.OrdinalIgnoreCase);
        var ordered = new List<HostedSqlTable>(tables.Count);
        while (ready.Count > 0)
        {
            var name = ready.Min!;
            ready.Remove(name);
            ordered.Add(byName[name]);
            foreach (var child in children[name].OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                indegree[child]--;
                if (indegree[child] == 0)
                {
                    ready.Add(child);
                }
            }
        }

        if (ordered.Count != tables.Count)
        {
            throw new HostedDataException(
                "The restored tables contain a foreign-key cycle that cannot be staged safely.",
                "restore_dependency_cycle");
        }

        return ordered;
    }

    public static async Task<List<HostedTenantExportRecord>> ReadTenantRecordsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        HostedSqlTable table,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var columns = string.Join(", ", table.Columns.Select(column => Quote(column.Name)));
        var orderBy = string.Join(", ", table.KeyColumns.Select(key => Quote(key)));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = table.HasOrganizationId
            ? $"SELECT {columns} FROM dbo.{Quote(table.Name)} WHERE [organization_id] = @org ORDER BY {orderBy};"
            : $"SELECT {columns} FROM dbo.{Quote(table.Name)} ORDER BY {orderBy};";
        command.Parameters.AddWithValue("@org", organizationId);
        var records = new List<HostedTenantExportRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new JsonObject();
            for (var index = 0; index < table.Columns.Count; index++)
            {
                row[table.Columns[index].Name] = EncodeReaderValue(reader, index);
            }

            var payload = row.ToJsonString();
            var recordId = BuildRecordId(table, row, payload);
            records.Add(new HostedTenantExportRecord(table.Name, recordId, payload));
        }

        return records;
    }

    public static async Task<long> CountTenantRowsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IReadOnlyList<HostedSqlTable> tables,
        string organizationId,
        CancellationToken cancellationToken)
    {
        long total = 0;
        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = table.HasOrganizationId
                ? $"SELECT COUNT(*) FROM dbo.{Quote(table.Name)} WHERE [organization_id] = @org;"
                : $"SELECT COUNT(*) FROM dbo.{Quote(table.Name)};";
            command.Parameters.AddWithValue("@org", organizationId);
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            total += result is null or DBNull
                ? 0
                : Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }

        return total;
    }

    public static async Task InsertTenantRecordsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        HostedSqlTable table,
        IReadOnlyList<HostedTenantExportRecord> records,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var rows = new List<JsonObject>(records.Count);
        foreach (var record in records)
        {
            JsonObject? row;
            try
            {
                row = JsonNode.Parse(record.PayloadJson) as JsonObject;
            }
            catch (JsonException)
            {
                throw new HostedDataException(
                    $"Exported record '{record.RecordId}' in '{table.Name}' is not valid JSON.",
                    "restore_record_invalid");
            }

            if (row is null)
            {
                throw new HostedDataException(
                    $"Exported record '{record.RecordId}' in '{table.Name}' is not an object.",
                    "restore_record_invalid");
            }

            if (table.HasOrganizationId)
            {
                var value = row["organization_id"]?.GetValue<string>();
                if (!string.Equals(value, organizationId, StringComparison.Ordinal))
                {
                    throw new HostedDataException(
                        $"Exported record '{record.RecordId}' in '{table.Name}' belongs to another tenant or has no tenant.",
                        "restore_tenant_mismatch");
                }
            }

            rows.Add(row);
        }

        if (rows.Count == 0)
        {
            return;
        }

        var identity = table.Columns.SingleOrDefault(column => column.IsIdentity);
        var insertIdentity = identity is not null
            && rows.All(row => row.ContainsKey(identity.Name));
        if (insertIdentity)
        {
            await ExecuteAsync(
                    connection,
                    transaction,
                    $"SET IDENTITY_INSERT dbo.{Quote(table.Name)} ON;",
                    cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            foreach (var row in rows)
            {
                var columns = table.Columns
                    .Where(column => !column.IsComputed && row.ContainsKey(column.Name))
                    .ToArray();
                if (columns.Length == 0)
                {
                    throw new HostedDataException(
                        $"Exported record in '{table.Name}' has no insertable columns.",
                        "restore_record_invalid");
                }

                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var names = string.Join(", ", columns.Select(column => Quote(column.Name)));
                var values = string.Join(", ", columns.Select((_, index) => $"@p{index}"));
                command.CommandText =
                    $"INSERT INTO dbo.{Quote(table.Name)} ({names}) VALUES ({values});";
                for (var index = 0; index < columns.Length; index++)
                {
                    var node = row[columns[index].Name];
                    command.Parameters.AddWithValue(
                        $"@p{index}",
                        DecodeSqlValue(node, columns[index]) ?? DBNull.Value);
                }

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (insertIdentity)
            {
                await ExecuteAsync(
                        connection,
                        transaction,
                        $"SET IDENTITY_INSERT dbo.{Quote(table.Name)} OFF;",
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
    }

    public static async Task DeleteTenantRowsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        HostedSqlTable table,
        string organizationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = table.HasOrganizationId
            ? $"DELETE FROM dbo.{Quote(table.Name)} WHERE [organization_id] = @org;"
            : $"DELETE FROM dbo.{Quote(table.Name)};";
        command.Parameters.AddWithValue("@org", organizationId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string BuildRecordId(HostedSqlTable table, JsonObject row, string payload)
    {
        var keyParts = new List<string>();
        foreach (var key in table.KeyColumns)
        {
            if (!row.TryGetPropertyValue(key, out var node))
            {
                keyParts.Clear();
                break;
            }

            keyParts.Add(node is null ? "<null>" : node.ToJsonString().Trim('"'));
        }

        if (keyParts.Count > 0)
        {
            var value = string.Join("|", keyParts);
            if (value.Length <= 200 && value.All(ch => !char.IsControl(ch)))
            {
                return value;
            }
        }

        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)))
            .ToLowerInvariant();
        return $"{table.Name}:{hash[..40]}";
    }

    public static JsonNode? EncodeReaderValue(SqlDataReader reader, int index)
    {
        if (reader.IsDBNull(index))
        {
            return null;
        }

        var value = reader.GetValue(index);
        return value switch
        {
            string text => JsonValue.Create(text),
            bool flag => JsonValue.Create(flag),
            byte byteValue => JsonValue.Create(byteValue),
            short shortValue => JsonValue.Create(shortValue),
            int intValue => JsonValue.Create(intValue),
            long longValue => JsonValue.Create(longValue),
            float floatValue => JsonValue.Create(floatValue),
            double doubleValue => JsonValue.Create(doubleValue),
            decimal decimalValue => JsonValue.Create(decimalValue),
            Guid guid => JsonValue.Create(guid.ToString()),
            DateTimeOffset offset => JsonValue.Create(offset.ToString("O", CultureInfo.InvariantCulture)),
            DateTime dateTime => JsonValue.Create(dateTime.ToString("O", CultureInfo.InvariantCulture)),
            TimeSpan timeSpan => JsonValue.Create(timeSpan.ToString("c", CultureInfo.InvariantCulture)),
            byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
            _ => throw new HostedDataException(
                $"SQL value type '{value.GetType().Name}' is not supported by hosted export.",
                "export_value_unsupported"),
        };
    }

    public static object? DecodeSqlValue(JsonNode? node, HostedSqlColumn column)
    {
        if (node is null)
        {
            return null;
        }

        var type = column.TypeName.ToLowerInvariant();
        if (node is not JsonValue value)
        {
            throw new HostedDataException(
                $"Value for column '{column.Name}' is not a scalar.",
                "restore_value_invalid");
        }

        try
        {
            return type switch
            {
                "nvarchar" or "varchar" or "nchar" or "char" or "ntext" or "text" or "xml" =>
                    value.GetValue<string>(),
                "int" => value.GetValue<int>(),
                "bigint" => value.GetValue<long>(),
                "smallint" => value.GetValue<short>(),
                "tinyint" => value.GetValue<byte>(),
                "bit" => value.GetValue<bool>(),
                "decimal" or "numeric" or "money" or "smallmoney" => value.GetValue<decimal>(),
                "float" => value.GetValue<double>(),
                "real" => value.GetValue<float>(),
                "binary" or "varbinary" or "image" =>
                    Convert.FromBase64String(value.GetValue<string>()),
                "uniqueidentifier" => Guid.Parse(value.GetValue<string>()),
                "datetimeoffset" => DateTimeOffset.Parse(
                    value.GetValue<string>(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
                "date" or "datetime" or "datetime2" or "smalldatetime" =>
                    DateTime.Parse(
                        value.GetValue<string>(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind),
                "time" => TimeSpan.Parse(value.GetValue<string>(), CultureInfo.InvariantCulture),
                _ => throw new HostedDataException(
                    $"SQL column type '{column.TypeName}' is not supported by hosted restore.",
                    "restore_value_unsupported"),
            };
        }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException or OverflowException or JsonException)
        {
            throw new HostedDataException(
                $"Value for column '{column.Name}' is not valid for {column.TypeName}.",
                "restore_value_invalid");
        }
    }
}
