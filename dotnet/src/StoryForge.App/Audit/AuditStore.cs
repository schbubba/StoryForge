using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

/// <summary>
/// The only writer of the separate audit database. Events are append-only and
/// hash-chained; retention can remove one old prefix and moves the chain anchor.
/// </summary>
internal sealed partial class AuditStore
{
    public const string GenesisHash =
        "0000000000000000000000000000000000000000000000000000000000000000";

    private readonly string _connectionString;
    private readonly object _gate = new();

    internal object SyncRoot => _gate;

    public AuditStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA busy_timeout = 5000;
                CREATE TABLE IF NOT EXISTS audit_control (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    purge_active INTEGER NOT NULL DEFAULT 0,
                    anchor_sequence INTEGER NOT NULL DEFAULT 0,
                    anchor_hash TEXT NOT NULL,
                    head_sequence INTEGER NOT NULL DEFAULT 0,
                    head_hash TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS audit_events (
                    sequence INTEGER PRIMARY KEY,
                    event_id TEXT NOT NULL UNIQUE,
                    schema_version INTEGER NOT NULL,
                    event_type TEXT NOT NULL,
                    category TEXT NOT NULL,
                    occurred_at TEXT NOT NULL,
                    recorded_at TEXT NOT NULL,
                    outcome TEXT NOT NULL,
                    severity TEXT NOT NULL,
                    actor_type TEXT NOT NULL,
                    actor_id TEXT NULL,
                    actor_name TEXT NOT NULL,
                    delegation_json TEXT NOT NULL,
                    target_type TEXT NULL,
                    target_id TEXT NULL,
                    action TEXT NOT NULL,
                    reason TEXT NULL,
                    metadata_json TEXT NOT NULL,
                    source_service TEXT NOT NULL,
                    source_host TEXT NULL,
                    source_client TEXT NULL,
                    source_session_id TEXT NULL,
                    source_request_id TEXT NULL,
                    source_correlation_id TEXT NULL,
                    source_remote_address TEXT NULL,
                    previous_hash TEXT NOT NULL,
                    hash TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS audit_events_recorded_at
                    ON audit_events (recorded_at);
                CREATE INDEX IF NOT EXISTS audit_events_event_type
                    ON audit_events (event_type);
                CREATE TABLE IF NOT EXISTS audit_service_tokens (
                    token_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    role TEXT NOT NULL,
                    token_hash TEXT NOT NULL UNIQUE,
                    created_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                CREATE TRIGGER IF NOT EXISTS audit_events_no_update
                BEFORE UPDATE ON audit_events
                BEGIN
                    SELECT RAISE(ABORT, 'audit_events is append-only');
                END;
                CREATE TRIGGER IF NOT EXISTS audit_events_no_delete
                BEFORE DELETE ON audit_events
                WHEN (SELECT purge_active FROM audit_control WHERE id = 1) = 0
                BEGIN
                    SELECT RAISE(ABORT, 'audit_events is append-only');
                END;
                """;
            command.ExecuteNonQuery();
            using (var columns = connection.CreateCommand())
            {
                columns.CommandText = "PRAGMA table_info(audit_control)";
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var reader = columns.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        names.Add(reader.GetString(1));
                    }
                }

                if (!names.Contains("head_sequence"))
                {
                    using var addSequence = connection.CreateCommand();
                    addSequence.CommandText =
                        "ALTER TABLE audit_control ADD COLUMN head_sequence INTEGER NOT NULL DEFAULT 0";
                    addSequence.ExecuteNonQuery();
                }

                if (!names.Contains("head_hash"))
                {
                    using var addHash = connection.CreateCommand();
                    addHash.CommandText =
                        "ALTER TABLE audit_control ADD COLUMN head_hash TEXT NOT NULL DEFAULT '0000000000000000000000000000000000000000000000000000000000000000'";
                    addHash.ExecuteNonQuery();
                }
            }

            using (var seed = connection.CreateCommand())
            {
                seed.CommandText = """
                    INSERT OR IGNORE INTO audit_control
                        (id, purge_active, anchor_sequence, anchor_hash, head_sequence, head_hash)
                    VALUES (1, 0, 0, $hash, 0, $hash);
                    UPDATE audit_control
                    SET head_sequence = COALESCE(
                            (SELECT MAX(sequence) FROM audit_events), 0),
                        head_hash = COALESCE(
                            (SELECT hash FROM audit_events ORDER BY sequence DESC LIMIT 1),
                            anchor_hash)
                    WHERE id = 1
                      AND head_sequence = 0
                      AND EXISTS (SELECT 1 FROM audit_events);
                    """;
                seed.Parameters.AddWithValue("$hash", GenesisHash);
                seed.ExecuteNonQuery();
            }

            HostPermissions.RestrictFile(DatabasePath);
        }
    }

    public AuditEventRecord Append(
        AuditEventSubmission submission,
        string producerService,
        out bool duplicate)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var record = AppendWithin(
                connection,
                transaction,
                submission,
                producerService,
                DateTimeOffset.UtcNow,
                out duplicate);
            transaction.Commit();
            return record;
        }
    }

    public bool IsAvailable()
    {
        try
        {
            lock (_gate)
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT 1 FROM audit_control WHERE id = 1";
                return command.ExecuteScalar() is not null;
            }
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public AuditEventRecord? Get(string eventId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = SelectColumns + " FROM audit_events WHERE event_id = $id";
            command.Parameters.AddWithValue("$id", eventId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRecord(reader) : null;
        }
    }

    public AuditQueryResponse Query(AuditQuery query)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var limit = Math.Clamp(query.Limit, 1, 200);
            var where = BuildWhere(command, query);
            command.CommandText =
                SelectColumns
                + " FROM audit_events "
                + where
                + " ORDER BY sequence ASC LIMIT $limit";
            command.Parameters.AddWithValue("$limit", limit + 1);
            using var reader = command.ExecuteReader();
            var items = new List<AuditEventRecord>();
            while (reader.Read())
            {
                items.Add(ReadRecord(reader));
            }

            var hasMore = items.Count > limit;
            if (hasMore)
            {
                items.RemoveAt(items.Count - 1);
            }

            return new AuditQueryResponse(
                items,
                hasMore && items.Count > 0 ? items[^1].Sequence : null,
                items.Count);
        }
    }

    public IReadOnlyList<AuditEventRecord> Export(AuditQuery query, int maxRows = 10000)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var where = BuildWhere(command, query);
            command.CommandText =
                SelectColumns
                + " FROM audit_events "
                + where
                + " ORDER BY sequence ASC LIMIT $limit";
            var max = Math.Clamp(maxRows, 1, 10000);
            var requested = query.Limit > 0 ? Math.Min(query.Limit, max) : max;
            command.Parameters.AddWithValue("$limit", Math.Max(1, requested));
            using var reader = command.ExecuteReader();
            var items = new List<AuditEventRecord>();
            while (reader.Read())
            {
                items.Add(ReadRecord(reader));
            }

            return items;
        }
    }

    public AuditIntegrityReport VerifyIntegrity()
    {
        lock (_gate)
        {
            using var connection = Open();
            return AuditIntegrityVerifier.VerifyConnection(connection);
        }
    }

    public AuditRetentionResult PurgeBefore(
        DateTimeOffset cutoff,
        string actorName,
        string producerService)
    {
        if (cutoff >= DateTimeOffset.UtcNow)
        {
            throw new AuditRequestException(
                400,
                "invalid_retention_cutoff",
                "The retention cutoff must be in the past.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var anchor = AuditIntegrityVerifier.ReadAnchor(connection, transaction);
            var keepSequence = ScalarLong(
                connection,
                transaction,
                "SELECT MIN(sequence) FROM audit_events WHERE recorded_at >= $cutoff",
                ("$cutoff", Format(cutoff)));
            var lastDeletedSequence = keepSequence is null
                ? ScalarLong(
                    connection,
                    transaction,
                    "SELECT MAX(sequence) FROM audit_events",
                    null) ?? anchor.Sequence
                : ScalarLong(
                    connection,
                    transaction,
                    "SELECT MAX(sequence) FROM audit_events WHERE sequence < $keep",
                    ("$keep", keepSequence)) ?? anchor.Sequence;
            if (lastDeletedSequence <= anchor.Sequence)
            {
                transaction.Rollback();
                return new AuditRetentionResult(0, anchor.Sequence, anchor.Hash);
            }

            var lastDeletedHash = ScalarString(
                connection,
                transaction,
                "SELECT hash FROM audit_events WHERE sequence = $sequence",
                ("$sequence", lastDeletedSequence))
                ?? anchor.Hash;
            using (var enable = connection.CreateCommand())
            {
                enable.Transaction = transaction;
                enable.CommandText = "UPDATE audit_control SET purge_active = 1 WHERE id = 1";
                enable.ExecuteNonQuery();
            }

            long deleted;
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                if (keepSequence is null)
                {
                    delete.CommandText = "DELETE FROM audit_events";
                }
                else
                {
                    delete.CommandText =
                        "DELETE FROM audit_events WHERE sequence < $keep";
                    delete.Parameters.AddWithValue("$keep", keepSequence.Value);
                }

                deleted = delete.ExecuteNonQuery();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE audit_control
                    SET purge_active = 0,
                        anchor_sequence = $sequence,
                        anchor_hash = $hash
                    WHERE id = 1
                    """;
                update.Parameters.AddWithValue("$sequence", lastDeletedSequence);
                update.Parameters.AddWithValue("$hash", lastDeletedHash);
                update.ExecuteNonQuery();
            }

            AppendWithin(
                connection,
                transaction,
                new AuditEventSubmission(
                    AuditContract.SchemaVersion,
                    null,
                    "audit.retention.purged",
                    "administration",
                    DateTimeOffset.UtcNow,
                    "success",
                    "warning",
                    new AuditActorRef("service", null, actorName),
                    null,
                    new AuditTargetRef("audit_retention", null),
                    "purge",
                    null,
                    JsonSerializer.SerializeToElement(
                        new { deletedCount = deleted, cutoff = Format(cutoff), lastDeletedSequence },
                        AuditContract.Json),
                    new AuditSourceRef(producerService)),
                producerService,
                DateTimeOffset.UtcNow,
                out _);
            transaction.Commit();
            return new AuditRetentionResult(deleted, lastDeletedSequence, lastDeletedHash);
        }
    }

    public void Validate(AuditEventSubmission submission, string producerService) =>
        NormalizeSubmission(submission, producerService);

    public void BackupTo(string backupPath) =>
        AuditBackup.BackupTo(this, backupPath);

    public static void RestoreFrom(string backupPath, string databasePath, bool force) =>
        AuditBackup.RestoreFrom(backupPath, databasePath, force);

    public static AuditIntegrityReport VerifyFile(string databasePath) =>
        AuditIntegrityVerifier.VerifyFile(databasePath);

    public static AuditIntegrityReport VerifyConnection(SqliteConnection connection) =>
        AuditIntegrityVerifier.VerifyConnection(connection);

    private AuditEventRecord AppendWithin(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AuditEventSubmission submission,
        string producerService,
        DateTimeOffset recordedAt,
        out bool duplicate)
    {
        var normalized = NormalizeSubmission(submission, producerService);
        var existing = FindByEventId(connection, transaction, normalized.EventId);
        if (existing is not null)
        {
            if (!SamePayload(existing, normalized))
            {
                throw new AuditRequestException(
                    409,
                    "event_id_conflict",
                    "An event with this id already exists with different content.");
            }

            duplicate = true;
            return ToRecord(existing);
        }

        duplicate = false;
        var last = ScalarString(
            connection,
            transaction,
            "SELECT hash FROM audit_events ORDER BY sequence DESC LIMIT 1",
            null);
        if (last is null)
        {
            last = AuditIntegrityVerifier.ReadAnchor(connection, transaction).Hash;
        }

        var lastSequence = ScalarLong(
            connection,
            transaction,
            "SELECT MAX(sequence) FROM audit_events",
            null);
        var anchor = AuditIntegrityVerifier.ReadAnchor(connection, transaction);
        var sequence = (lastSequence ?? anchor.Sequence) + 1;
        var row = new AuditStoredRow(
            sequence,
            normalized.EventId,
            normalized.SchemaVersion,
            normalized.EventType,
            normalized.Category,
            normalized.OccurredAt,
            Format(recordedAt),
            normalized.Outcome,
            normalized.Severity,
            normalized.ActorType,
            normalized.ActorId,
            normalized.ActorName,
            normalized.DelegationJson,
            normalized.TargetType,
            normalized.TargetId,
            normalized.Action,
            normalized.Reason,
            normalized.MetadataJson,
            normalized.SourceService,
            normalized.SourceHost,
            normalized.SourceClient,
            normalized.SourceSessionId,
            normalized.SourceRequestId,
            normalized.SourceCorrelationId,
            normalized.SourceRemoteAddress,
            last,
            string.Empty);
        row = row with { Hash = AuditIntegrityVerifier.ComputeHash(row) };

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO audit_events (
                sequence, event_id, schema_version, event_type, category,
                occurred_at, recorded_at, outcome, severity,
                actor_type, actor_id, actor_name, delegation_json,
                target_type, target_id, action, reason, metadata_json,
                source_service, source_host, source_client, source_session_id,
                source_request_id, source_correlation_id, source_remote_address,
                previous_hash, hash)
            VALUES (
                $sequence, $event_id, $schema_version, $event_type, $category,
                $occurred_at, $recorded_at, $outcome, $severity,
                $actor_type, $actor_id, $actor_name, $delegation_json,
                $target_type, $target_id, $action, $reason, $metadata_json,
                $source_service, $source_host, $source_client, $source_session_id,
                $source_request_id, $source_correlation_id, $source_remote_address,
                $previous_hash, $hash)
            """;
        Add(insert, "$sequence", row.Sequence);
        Add(insert, "$event_id", row.EventId);
        Add(insert, "$schema_version", row.SchemaVersion);
        Add(insert, "$event_type", row.EventType);
        Add(insert, "$category", row.Category);
        Add(insert, "$occurred_at", row.OccurredAt);
        Add(insert, "$recorded_at", row.RecordedAt);
        Add(insert, "$outcome", row.Outcome);
        Add(insert, "$severity", row.Severity);
        Add(insert, "$actor_type", row.ActorType);
        Add(insert, "$actor_id", row.ActorId);
        Add(insert, "$actor_name", row.ActorName);
        Add(insert, "$delegation_json", row.DelegationJson);
        Add(insert, "$target_type", row.TargetType);
        Add(insert, "$target_id", row.TargetId);
        Add(insert, "$action", row.Action);
        Add(insert, "$reason", row.Reason);
        Add(insert, "$metadata_json", row.MetadataJson);
        Add(insert, "$source_service", row.SourceService);
        Add(insert, "$source_host", row.SourceHost);
        Add(insert, "$source_client", row.SourceClient);
        Add(insert, "$source_session_id", row.SourceSessionId);
        Add(insert, "$source_request_id", row.SourceRequestId);
        Add(insert, "$source_correlation_id", row.SourceCorrelationId);
        Add(insert, "$source_remote_address", row.SourceRemoteAddress);
        Add(insert, "$previous_hash", row.PreviousHash);
        Add(insert, "$hash", row.Hash);
        insert.ExecuteNonQuery();
        using var head = connection.CreateCommand();
        head.Transaction = transaction;
        head.CommandText =
            "UPDATE audit_control SET head_sequence = $sequence, head_hash = $hash WHERE id = 1";
        head.Parameters.AddWithValue("$sequence", row.Sequence);
        head.Parameters.AddWithValue("$hash", row.Hash);
        head.ExecuteNonQuery();
        return ToRecord(row);
    }

    private static AuditStoredRow? FindByEventId(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SelectColumns + " FROM audit_events WHERE event_id = $id";
        command.Parameters.AddWithValue("$id", eventId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRow(reader) : null;
    }

    private static string BuildWhere(SqliteCommand command, AuditQuery query)
    {
        var clauses = new List<string>();
        AddFilter(clauses, command, "event_type", "$eventType", query.EventType);
        AddFilter(clauses, command, "category", "$category", query.Category);
        AddFilter(clauses, command, "actor_id", "$actorId", query.ActorId);
        AddFilter(clauses, command, "actor_name", "$actorName", query.ActorName);
        AddFilter(clauses, command, "target_type", "$targetType", query.TargetType);
        AddFilter(clauses, command, "target_id", "$targetId", query.TargetId);
        AddFilter(clauses, command, "outcome", "$outcome", query.Outcome);
        if (query.From is { } from)
        {
            clauses.Add("recorded_at >= $from");
            command.Parameters.AddWithValue("$from", Format(from));
        }

        if (query.To is { } to)
        {
            clauses.Add("recorded_at <= $to");
            command.Parameters.AddWithValue("$to", Format(to));
        }

        if (query.AfterSequence is { } after)
        {
            clauses.Add("sequence > $after");
            command.Parameters.AddWithValue("$after", after);
        }

        return clauses.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", clauses);
    }

    private static void AddFilter(
        List<string> clauses,
        SqliteCommand command,
        string column,
        string parameter,
        string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        clauses.Add($"{column} = {parameter}");
        command.Parameters.AddWithValue(parameter, value.Trim());
    }

    private static long? ScalarLong(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        (string Name, object Value)? parameter)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText = sql;
        if (parameter is { } item)
        {
            command.Parameters.AddWithValue(item.Name, item.Value);
        }

        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static string? ScalarString(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        (string Name, object Value)? parameter)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText = sql;
        if (parameter is { } item)
        {
            command.Parameters.AddWithValue(item.Name, item.Value);
        }

        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static AuditEventRecord ToRecord(AuditStoredRow row) =>
        new(
            row.Sequence,
            row.EventId,
            row.SchemaVersion,
            row.EventType,
            row.Category,
            ParseTime(row.OccurredAt),
            ParseTime(row.RecordedAt),
            row.Outcome,
            row.Severity,
            new AuditActorRef(row.ActorType, row.ActorId, row.ActorName),
            JsonSerializer.Deserialize<List<AuditActorRef>>(
                row.DelegationJson,
                AuditContract.Json) ?? [],
            row.TargetType is null
                ? null
                : new AuditTargetRef(row.TargetType, row.TargetId),
            row.Action,
            row.Reason,
            AuditRedaction.ParseMetadata(row.MetadataJson),
            new AuditSourceRef(
                row.SourceService,
                row.SourceHost,
                row.SourceClient,
                row.SourceSessionId,
                row.SourceRequestId,
                row.SourceCorrelationId,
                row.SourceRemoteAddress),
            row.PreviousHash,
            row.Hash);

    internal const string SelectColumns = """
        SELECT sequence, event_id, schema_version, event_type, category,
               occurred_at, recorded_at, outcome, severity,
               actor_type, actor_id, actor_name, delegation_json,
               target_type, target_id, action, reason, metadata_json,
               source_service, source_host, source_client, source_session_id,
               source_request_id, source_correlation_id, source_remote_address,
               previous_hash, hash
        """;

    private static AuditEventRecord ReadRecord(SqliteDataReader reader) =>
        ToRecord(ReadRow(reader));

    internal static AuditStoredRow ReadRow(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetString(11),
            reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.GetString(17),
            reader.GetString(18),
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : reader.GetString(22),
            reader.IsDBNull(23) ? null : reader.GetString(23),
            reader.IsDBNull(24) ? null : reader.GetString(24),
            reader.GetString(25),
            reader.GetString(26));

    internal SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

}
