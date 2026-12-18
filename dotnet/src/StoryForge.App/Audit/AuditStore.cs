using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

/// <summary>
/// The only writer of the separate audit database. Events are append-only and
/// hash-chained; retention can remove one old prefix and moves the chain anchor.
/// </summary>
internal sealed class AuditStore
{
    public const string GenesisHash =
        "0000000000000000000000000000000000000000000000000000000000000000";

    private readonly string _connectionString;
    private readonly object _gate = new();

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
            return VerifyConnection(connection);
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
            var anchor = ReadAnchor(connection, transaction);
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

    public void BackupTo(string backupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var destination = Path.GetFullPath(backupPath);
        if (SamePath(destination, DatabasePath))
        {
            throw new InvalidOperationException(
                "The audit backup path must differ from the live audit database.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        DeleteDatabaseFiles(temporary);
        try
        {
            lock (_gate)
            {
                using var source = Open();
                using var targetConnection = new SqliteConnection(
                    new SqliteConnectionStringBuilder
                    {
                        DataSource = temporary,
                        Pooling = false,
                    }.ToString());
                targetConnection.Open();
                source.BackupDatabase(targetConnection);
            }

            HostPermissions.RestrictFile(temporary);
            DeleteDatabaseFiles(destination);
            File.Move(temporary, destination, overwrite: true);
            HostPermissions.RestrictFile(destination);
        }
        finally
        {
            DeleteDatabaseFiles(temporary);
        }
    }

    public static void RestoreFrom(string backupPath, string databasePath, bool force)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var sourcePath = Path.GetFullPath(backupPath);
        var destination = Path.GetFullPath(databasePath);
        if (SamePath(sourcePath, destination))
        {
            throw new ArgumentException(
                "The audit backup path must differ from the restore destination.",
                nameof(backupPath));
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The audit backup was not found.", sourcePath);
        }

        if (File.Exists(destination) && !force)
        {
            throw new IOException(
                "The audit database already exists. Pass --force to replace it.");
        }

        using (var source = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
        {
            source.Open();
            var report = VerifyConnection(source);
            if (!report.Valid)
            {
                throw new InvalidDataException(
                    $"The audit backup failed integrity verification: {report.Failure}");
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        DeleteDatabaseFiles(destination);

        using (var source = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
        {
            source.Open();
            using var target = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = destination,
                    Pooling = false,
                }.ToString());
            target.Open();
            source.BackupDatabase(target);
        }

        HostPermissions.RestrictFile(destination);
        var restored = new AuditStore(destination);
        var after = restored.VerifyIntegrity();
        if (!after.Valid)
        {
            DeleteDatabaseFiles(destination);
            throw new InvalidDataException(
                $"The restored audit database failed integrity verification: {after.Failure}");
        }
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    private static void DeleteDatabaseFiles(string path)
    {
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }

    public static AuditIntegrityReport VerifyFile(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(databasePath),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        return VerifyConnection(connection);
    }

    public static AuditIntegrityReport VerifyConnection(SqliteConnection connection)
    {
        var anchor = ReadAnchor(connection, null);
        var previous = anchor.Hash;
        var expectedSequence = anchor.Sequence + 1;
        long checkedCount = 0;
        long first = 0;
        long last = anchor.Sequence;
        string? failure = null;

        using var command = connection.CreateCommand();
        command.CommandText = SelectColumns + " FROM audit_events ORDER BY sequence ASC";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = ReadRow(reader);
            checkedCount++;
            if (first == 0)
            {
                first = row.Sequence;
            }

            last = row.Sequence;
            if (row.Sequence != expectedSequence)
            {
                failure = $"Expected sequence {expectedSequence} but found {row.Sequence}.";
                break;
            }

            if (!string.Equals(row.PreviousHash, previous, StringComparison.Ordinal))
            {
                failure = $"Previous hash mismatch at sequence {row.Sequence}.";
                break;
            }

            var computed = ComputeHash(row);
            if (!string.Equals(computed, row.Hash, StringComparison.Ordinal))
            {
                failure = $"Hash mismatch at sequence {row.Sequence}.";
                break;
            }

            previous = row.Hash;
            expectedSequence++;
        }

        if (failure is null)
        {
            var head = ReadHead(connection, null);
            if (checkedCount == 0
                && (head.Sequence != anchor.Sequence
                    || !string.Equals(head.Hash, anchor.Hash, StringComparison.Ordinal)))
            {
                failure = "The audit event log head does not match the anchor.";
            }
            else if (checkedCount > 0
                && (last != head.Sequence
                    || !string.Equals(previous, head.Hash, StringComparison.Ordinal)))
            {
                failure = $"The audit event log was truncated or tampered: head checkpoint mismatch after sequence {last}.";
            }
        }

        return new AuditIntegrityReport(
            failure is null,
            checkedCount,
            first,
            last,
            anchor.Sequence,
            anchor.Hash,
            failure,
            DateTimeOffset.UtcNow);
    }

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
            last = ReadAnchor(connection, transaction).Hash;
        }

        var lastSequence = ScalarLong(
            connection,
            transaction,
            "SELECT MAX(sequence) FROM audit_events",
            null);
        var anchor = ReadAnchor(connection, transaction);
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
        row = row with { Hash = ComputeHash(row) };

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

    internal static AuditEventSubmission NormalizeForSpool(
        AuditEventSubmission submission,
        string producerService)
    {
        var normalized = NormalizeSubmission(submission, producerService);
        return new AuditEventSubmission(
            normalized.SchemaVersion,
            normalized.EventId,
            normalized.EventType,
            normalized.Category,
            submission.OccurredAt,
            normalized.Outcome,
            normalized.Severity,
            new AuditActorRef(
                normalized.ActorType,
                normalized.ActorId,
                normalized.ActorName),
            JsonSerializer.Deserialize<List<AuditActorRef>>(
                normalized.DelegationJson,
                AuditContract.Json),
            normalized.TargetType is null
                ? null
                : new AuditTargetRef(normalized.TargetType, normalized.TargetId),
            normalized.Action,
            normalized.Reason,
            AuditRedaction.ParseMetadata(normalized.MetadataJson),
            new AuditSourceRef(
                normalized.SourceService,
                normalized.SourceHost,
                normalized.SourceClient,
                normalized.SourceSessionId,
                normalized.SourceRequestId,
                normalized.SourceCorrelationId,
                normalized.SourceRemoteAddress));
    }

    private static NormalizedSubmission NormalizeSubmission(
        AuditEventSubmission submission,
        string producerService)
    {
        ArgumentNullException.ThrowIfNull(submission);
        if (submission.SchemaVersion != AuditContract.SchemaVersion)
        {
            throw new AuditRequestException(
                400,
                "unsupported_schema_version",
                $"schemaVersion must be {AuditContract.SchemaVersion}.");
        }

        if (submission.OccurredAt == default)
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                "The field 'occurredAt' is required.");
        }

        if (submission.OccurredAt > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                "The field 'occurredAt' cannot be in the future.");
        }

        var eventType = Required(
            submission.EventType,
            100,
            "eventType",
            "^[a-z][a-z0-9_]*(\\.[a-z0-9_]+)+$");
        var category = Required(submission.Category, 64, "category", null);
        if (!AuditContract.Categories.Contains(category, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_category",
                $"Unknown audit category '{category}'.");
        }

        var outcome = Required(submission.Outcome, 32, "outcome", null);
        if (!AuditContract.Outcomes.Contains(outcome, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_outcome",
                $"Unknown audit outcome '{outcome}'.");
        }

        var severity = Required(submission.Severity, 32, "severity", null);
        if (!AuditContract.Severities.Contains(severity, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_severity",
                $"Unknown audit severity '{severity}'.");
        }

        if (submission.Actor is null)
        {
            throw new AuditRequestException(
                400,
                "invalid_actor",
                "An audit actor is required.");
        }

        var actorType = Required(submission.Actor.Type, 32, "actor.type", null);
        if (!AuditContract.ActorTypes.Contains(actorType, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_actor",
                $"Unknown actor type '{actorType}'.");
        }

        var actorName = Required(submission.Actor.Name, 128, "actor.name", null);
        var actorId = Optional(submission.Actor.Id, 128, "actor.id");
        var action = Required(submission.Action, 100, "action", null);
        var reason = Optional(submission.Reason, 200, "reason");
        var delegation = new List<AuditActorRef>();
        if (submission.Delegation is not null)
        {
            if (submission.Delegation.Count > 8)
            {
                throw new AuditRequestException(
                    400,
                    "invalid_delegation",
                    "A delegation chain can have at most 8 actors.");
            }

            foreach (var item in submission.Delegation)
            {
                if (item is null)
                {
                    continue;
                }

                var type = Required(item.Type, 32, "delegation.type", null);
                if (!AuditContract.ActorTypes.Contains(type, StringComparer.Ordinal))
                {
                    throw new AuditRequestException(
                        400,
                        "invalid_delegation",
                        $"Unknown delegation actor type '{type}'.");
                }

                delegation.Add(new AuditActorRef(
                    type,
                    Optional(item.Id, 128, "delegation.id"),
                    Required(item.Name, 128, "delegation.name", null)));
            }
        }

        string? targetType = null;
        string? targetId = null;
        if (submission.Target is not null)
        {
            targetType = Required(submission.Target.Type, 64, "target.type", null);
            targetId = Optional(submission.Target.Id, 200, "target.id");
        }

        var metadataJson = AuditRedaction.NormalizeMetadata(submission.Metadata);
        var eventId = Optional(submission.EventId, 64, "eventId");
        if (eventId is null)
        {
            eventId = "aud_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16))
                .ToLowerInvariant();
        }
        else if (!System.Text.RegularExpressions.Regex.IsMatch(
                     eventId,
                     "^[A-Za-z0-9_.:-]+$"))
        {
            throw new AuditRequestException(
                400,
                "invalid_event_id",
                "eventId has an unsupported character.");
        }

        var source = submission.Source ?? new AuditSourceRef(producerService);
        var sourceService = Required(source.Service, 64, "source.service", null);
        if (!string.Equals(sourceService, producerService, StringComparison.Ordinal))
        {
            throw new AuditRequestException(
                403,
                "invalid_producer",
                $"This token cannot submit events for producer '{sourceService}'.");
        }

        return new NormalizedSubmission(
            eventId,
            submission.SchemaVersion,
            eventType,
            category,
            Format(submission.OccurredAt),
            outcome,
            severity,
            actorType,
            actorId,
            actorName,
            JsonSerializer.Serialize(delegation, AuditContract.Json),
            targetType,
            targetId,
            action,
            reason,
            metadataJson,
            sourceService,
            Optional(source.Host, 200, "source.host"),
            Optional(source.Client, 128, "source.client"),
            Optional(source.SessionId, 128, "source.sessionId"),
            Optional(source.RequestId, 128, "source.requestId"),
            Optional(source.CorrelationId, 128, "source.correlationId"),
            Optional(source.RemoteAddress, 128, "source.remoteAddress"),
            Format(DateTimeOffset.UtcNow));
    }

    private static bool SamePayload(
        AuditStoredRow existing,
        NormalizedSubmission normalized) =>
        existing.SchemaVersion == normalized.SchemaVersion
        && existing.EventType == normalized.EventType
        && existing.Category == normalized.Category
        && existing.OccurredAt == normalized.OccurredAt
        && existing.Outcome == normalized.Outcome
        && existing.Severity == normalized.Severity
        && existing.ActorType == normalized.ActorType
        && existing.ActorId == normalized.ActorId
        && existing.ActorName == normalized.ActorName
        && existing.DelegationJson == normalized.DelegationJson
        && existing.TargetType == normalized.TargetType
        && existing.TargetId == normalized.TargetId
        && existing.Action == normalized.Action
        && existing.Reason == normalized.Reason
        && existing.MetadataJson == normalized.MetadataJson
        && existing.SourceService == normalized.SourceService
        && existing.SourceHost == normalized.SourceHost
        && existing.SourceClient == normalized.SourceClient
        && existing.SourceSessionId == normalized.SourceSessionId
        && existing.SourceRequestId == normalized.SourceRequestId
        && existing.SourceCorrelationId == normalized.SourceCorrelationId
        && existing.SourceRemoteAddress == normalized.SourceRemoteAddress;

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

    private static (long Sequence, string Hash) ReadAnchor(
        SqliteConnection connection,
        SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText =
            "SELECT anchor_sequence, anchor_hash FROM audit_control WHERE id = 1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), reader.GetString(1))
            : (0, GenesisHash);
    }

    private static (long Sequence, string Hash) ReadHead(
        SqliteConnection connection,
        SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText =
            "SELECT head_sequence, head_hash FROM audit_control WHERE id = 1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), reader.GetString(1))
            : (0, GenesisHash);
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

    private static string ComputeHash(AuditStoredRow row)
    {
        var canonical = new AuditCanonicalEvent(
            row.Sequence,
            row.EventId,
            row.SchemaVersion,
            row.EventType,
            row.Category,
            row.OccurredAt,
            row.RecordedAt,
            row.Outcome,
            row.Severity,
            row.ActorType,
            row.ActorId,
            row.ActorName,
            row.DelegationJson,
            row.TargetType,
            row.TargetId,
            row.Action,
            row.Reason,
            row.MetadataJson,
            row.SourceService,
            row.SourceHost,
            row.SourceClient,
            row.SourceSessionId,
            row.SourceRequestId,
            row.SourceCorrelationId,
            row.SourceRemoteAddress,
            row.PreviousHash);
        var bytes = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(canonical, AuditContract.Json));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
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

    private const string SelectColumns = """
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

    private static AuditStoredRow ReadRow(SqliteDataReader reader) =>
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

    private SqliteConnection Open()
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

    private static string Required(
        string? value,
        int maxLength,
        string field,
        string? pattern)
    {
        var text = Optional(value, maxLength, field);
        if (text is null)
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                $"The field '{field}' is required.");
        }

        if (pattern is not null
            && !System.Text.RegularExpressions.Regex.IsMatch(text, pattern))
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                $"The field '{field}' has an unsupported format.");
        }

        return text;
    }

    private static string? Optional(string? value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > maxLength)
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                $"The field '{field}' is longer than {maxLength} characters.");
        }

        return text;
    }

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private sealed record NormalizedSubmission(
        string EventId,
        int SchemaVersion,
        string EventType,
        string Category,
        string OccurredAt,
        string Outcome,
        string Severity,
        string ActorType,
        string? ActorId,
        string ActorName,
        string DelegationJson,
        string? TargetType,
        string? TargetId,
        string Action,
        string? Reason,
        string MetadataJson,
        string SourceService,
        string? SourceHost,
        string? SourceClient,
        string? SourceSessionId,
        string? SourceRequestId,
        string? SourceCorrelationId,
        string? SourceRemoteAddress,
        string RecordedAt);
}
