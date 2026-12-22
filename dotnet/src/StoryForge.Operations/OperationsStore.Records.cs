using System.Text;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string RecordRowColumns = """
        record_id, organization_id, record_type_key, record_type_version,
        operation_id, state, fields_json, owner_user_id, created_at, updated_at
        """;
    private const int MaxRecordIndexFilters = 16;
    private const int MaxIndexFilterValueLength = 20000;

    public RecordCreateResult? CreateRecord(
        string organizationId,
        string operationId,
        string recordTypeKey,
        int? typeVersion,
        string? state,
        System.Text.Json.JsonElement? data,
        IReadOnlyList<RecordRelationInput>? relations,
        string? ownerUserId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireTypeKey(recordTypeKey);
        var cleanOwner = OptionalIdentifier(ownerUserId, "ownerUserId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadOperationRow(connection, transaction, organizationId, operationId) is null)
            {
                return null;
            }

            var definition = GetPublishedRecordTypeVersion(
                connection,
                transaction,
                organizationId,
                recordTypeKey,
                typeVersion)
                ?? throw new OperationsValidationException(
                    $"Record type '{recordTypeKey}' has no published version.");
            var initialState = definition.Schema.InitialState;
            if (state is not null)
            {
                RequireState(state, "state");
                if (!definition.Schema.States.Contains(state, StringComparer.Ordinal))
                {
                    throw new OperationsValidationException("state is not declared by the record type.");
                }

                if (!string.Equals(state, initialState, StringComparison.Ordinal))
                {
                    throw new OperationsValidationException(
                        "A new record must start in the initial state.");
                }
            }

            var payload = OperationsPayloadValidator.Validate(
                definition.Schema.Fields,
                data,
                "data");
            var relationRecords = ValidateRecordRelations(
                connection,
                transaction,
                organizationId,
                definition.Schema,
                relations ?? []);
            var recordId = OperationsIds.NewRecord();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO records (
                        record_id, organization_id, record_type_key, record_type_version,
                        operation_id, state, fields_json, owner_user_id, created_at, updated_at)
                    VALUES (
                        $record, $organization, $typeKey, $typeVersion,
                        $operation, $state, $fields, $owner, $created, $updated);
                    """;
                Add(command, "$record", recordId);
                Add(command, "$organization", organizationId);
                Add(command, "$typeKey", definition.TypeKey);
                Add(command, "$typeVersion", definition.Version);
                Add(command, "$operation", operationId);
                Add(command, "$state", initialState);
                Add(command, "$fields", payload.Json);
                Add(command, "$owner", cleanOwner);
                Add(command, "$created", Timestamp(now));
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            ReplaceRecordRelations(connection, transaction, organizationId, recordId, relationRecords, now);
            ReplaceRecordIndex(connection, transaction, organizationId, recordId, payload.Index);
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "record",
                recordId,
                "record.created",
                actor,
                "record.created",
                new Dictionary<string, object?>
                {
                    ["recordTypeKey"] = definition.TypeKey,
                    ["recordTypeVersion"] = definition.Version,
                    ["state"] = initialState,
                },
                now);
            transaction.Commit();
            var record = new RecordRecord(
                recordId,
                organizationId,
                definition.TypeKey,
                definition.Version,
                operationId,
                initialState,
                payload.Json,
                cleanOwner,
                now,
                now);
            return new RecordCreateResult(
                new RecordSnapshot(record, relationRecords, payload.Index),
                timelineId);
        }
    }

    public RecordSnapshot? GetRecord(
        string organizationId,
        string operationId,
        string recordId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(recordId, "recordId");
        lock (_gate)
        {
            using var connection = Open();
            var record = ReadRecordRow(
                connection,
                null,
                organizationId,
                operationId,
                recordId);
            return record is null ? null : BuildRecordSnapshot(connection, null, record);
        }
    }

    public IReadOnlyList<RecordSnapshot> ListRecords(
        string organizationId,
        string operationId,
        string? recordTypeKey = null,
        string? state = null,
        int limit = 50,
        int offset = 0,
        IReadOnlyList<OperationsIndexFilter>? indexFilters = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        if (recordTypeKey is not null)
        {
            RequireTypeKey(recordTypeKey);
        }

        if (state is not null)
        {
            RequireState(state, "state");
        }

        var normalizedFilters = NormalizeRecordIndexFilters(indexFilters);
        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var sql = new StringBuilder();
            sql.Append($"""
                SELECT {RecordRowColumns}
                FROM records
                WHERE organization_id = $organization AND operation_id = $operation
                  AND ($typeKey IS NULL OR record_type_key = $typeKey)
                  AND ($state IS NULL OR state = $state)
                """);
            for (var index = 0; index < normalizedFilters.Count; index++)
            {
                sql.Append($"""

                      AND EXISTS (
                          SELECT 1 FROM record_index AS ri{index}
                          WHERE ri{index}.organization_id = records.organization_id
                            AND ri{index}.record_id = records.record_id
                            AND ri{index}.field_name = $field{index}
                            AND ri{index}.value_text = $value{index}
                      )
                    """);
            }

            sql.Append("""

                ORDER BY updated_at DESC, record_id
                LIMIT $limit OFFSET $offset;
                """);
            command.CommandText = sql.ToString();
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            Add(command, "$typeKey", recordTypeKey);
            Add(command, "$state", state);
            for (var index = 0; index < normalizedFilters.Count; index++)
            {
                Add(command, $"$field{index}", normalizedFilters[index].FieldName);
                Add(command, $"$value{index}", normalizedFilters[index].Value);
            }

            Add(command, "$limit", boundedLimit);
            Add(command, "$offset", boundedOffset);
            var rows = new List<RecordRecord>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    rows.Add(ReadRecord(reader));
                }
            }

            return rows
                .Select(record => BuildRecordSnapshot(connection, null, record))
                .ToArray();
        }
    }

    public RecordChangeResult? UpdateRecord(
        string organizationId,
        string operationId,
        string recordId,
        System.Text.Json.JsonElement? data,
        string? state,
        IReadOnlyList<RecordRelationInput>? relations,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(recordId, "recordId");
        if (state is not null)
        {
            RequireState(state, "state");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRecordRow(
                connection,
                transaction,
                organizationId,
                operationId,
                recordId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var definition = GetRecordTypeVersion(
                connection,
                transaction,
                organizationId,
                current.RecordTypeKey,
                current.RecordTypeVersion)
                ?? throw new InvalidOperationException("The record type version is missing.");
            if (!string.Equals(
                    definition.State,
                    OperationsDefinitionStates.Published,
                    StringComparison.Ordinal))
            {
                throw new OperationsConflictException(
                    "The record type version is disabled and cannot accept updates.");
            }

            var previousSnapshot = BuildRecordSnapshot(connection, transaction, current);
            var changedFields = new List<string>();
            var fieldsJson = current.FieldsJson;
            IReadOnlyList<OperationsIndexEntry>? nextIndex = null;
            if (data is not null)
            {
                var payload = OperationsPayloadValidator.Validate(
                    definition.Schema.Fields,
                    data,
                    "data");
                if (!OperationsPayloadValidator.JsonEquals(payload.Json, current.FieldsJson))
                {
                    var changedNames = OperationsPayloadValidator.ChangedFieldNames(
                        definition.Schema.Fields,
                        current.FieldsJson,
                        payload.Json);
                    if (changedNames.Count == 0)
                    {
                        changedFields.Add("fields");
                    }
                    else
                    {
                        changedFields.AddRange(changedNames);
                    }

                    fieldsJson = payload.Json;
                    nextIndex = payload.Index;
                }
            }

            var nextState = current.State;
            if (state is not null && !string.Equals(state, current.State, StringComparison.Ordinal))
            {
                if (!definition.Schema.States.Contains(state, StringComparer.Ordinal))
                {
                    throw new OperationsValidationException(
                        "state is not declared by the record type.");
                }

                if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                    || !allowed.Contains(state, StringComparer.Ordinal))
                {
                    throw new OperationsConflictException(
                        $"The record cannot transition from '{current.State}' to '{state}'.");
                }

                nextState = state;
                changedFields.Add("state");
            }

            IReadOnlyList<RecordRelationRecord>? nextRelations = null;
            if (relations is not null)
            {
                nextRelations = ValidateRecordRelations(
                    connection,
                    transaction,
                    organizationId,
                    definition.Schema,
                    relations);
                if (!RelationSetsEqual(previousSnapshot.Relations, nextRelations))
                {
                    changedFields.Add("relations");
                }
                else
                {
                    nextRelations = null;
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new RecordChangeResult(
                    previousSnapshot,
                    previousSnapshot,
                    [],
                    string.Empty,
                    false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE records
                    SET state = $state, fields_json = $fields, updated_at = $updated
                    WHERE organization_id = $organization AND record_id = $record
                      AND operation_id = $operation;
                    """;
                Add(command, "$state", nextState);
                Add(command, "$fields", fieldsJson);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$record", recordId);
                Add(command, "$operation", operationId);
                command.ExecuteNonQuery();
            }

            if (nextIndex is not null)
            {
                ReplaceRecordIndex(connection, transaction, organizationId, recordId, nextIndex);
            }

            if (nextRelations is not null)
            {
                ReplaceRecordRelations(
                    connection,
                    transaction,
                    organizationId,
                    recordId,
                    nextRelations,
                    now);
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "record",
                recordId,
                "record.updated",
                actor,
                "record.updated",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            var updated = current with
            {
                State = nextState,
                FieldsJson = fieldsJson,
                UpdatedAt = now,
            };
            var currentSnapshot = BuildRecordSnapshot(
                connection,
                null,
                updated,
                nextRelations,
                nextIndex);
            return new RecordChangeResult(
                previousSnapshot,
                currentSnapshot,
                changedFields,
                timelineId,
                true);
        }
    }

    public void RestoreRecord(RecordSnapshot previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        var record = previous.Record;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE records
                    SET record_type_key = $typeKey, record_type_version = $typeVersion,
                        operation_id = $operation, state = $state,
                        fields_json = $fields, owner_user_id = $owner,
                        created_at = $created, updated_at = $updated
                    WHERE organization_id = $organization AND record_id = $record;
                    """;
                Add(command, "$typeKey", record.RecordTypeKey);
                Add(command, "$typeVersion", record.RecordTypeVersion);
                Add(command, "$operation", record.OperationId);
                Add(command, "$state", record.State);
                Add(command, "$fields", record.FieldsJson);
                Add(command, "$owner", record.OwnerUserId);
                Add(command, "$created", Timestamp(record.CreatedAt));
                Add(command, "$updated", Timestamp(record.UpdatedAt));
                Add(command, "$organization", record.OrganizationId);
                Add(command, "$record", record.RecordId);
                command.ExecuteNonQuery();
            }

            ReplaceRecordRelations(
                connection,
                transaction,
                record.OrganizationId,
                record.RecordId,
                previous.Relations,
                record.UpdatedAt);
            ReplaceRecordIndex(
                connection,
                transaction,
                record.OrganizationId,
                record.RecordId,
                previous.Index);
            if (!string.IsNullOrWhiteSpace(timelineId))
            {
                DeleteTimeline(connection, transaction, record.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    private static IReadOnlyList<RecordRelationRecord> ValidateRecordRelations(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        RecordTypeDefinitionSchema schema,
        IReadOnlyList<RecordRelationInput> requested)
    {
        if (requested.Count > 64)
        {
            throw new OperationsValidationException("A record can contain at most 64 relations.");
        }

        var definitions = schema.Relations.ToDictionary(relation => relation.Name, StringComparer.Ordinal);
        var values = new List<RecordRelationRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in requested)
        {
            if (input is null)
            {
                throw new OperationsValidationException("relations must not contain null entries.");
            }

            var relationName = input.Relation?.Trim() ?? string.Empty;
            if (!definitions.TryGetValue(relationName, out var definition))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' is not declared by the record type.");
            }

            var targetType = input.TargetType?.Trim() ?? string.Empty;
            if (!string.Equals(targetType, definition.Target, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' must target {definition.Target}.");
            }

            var targetId = input.TargetId?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(targetId, 200))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' requires a safe targetId.");
            }

            string? targetTypeKey = null;
            switch (targetType)
            {
                case "record":
                {
                    var target = ReadRecordRow(connection, transaction, organizationId, targetId)
                        ?? throw new OperationsValidationException(
                            $"Relation '{relationName}' target record was not found.");
                    if (definition.TargetTypeKey is not null
                        && !string.Equals(
                            target.RecordTypeKey,
                            definition.TargetTypeKey,
                            StringComparison.Ordinal))
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target record has the wrong type.");
                    }

                    targetTypeKey = target.RecordTypeKey;
                    break;
                }
                case "party":
                    if (!PartyExists(connection, transaction, organizationId, targetId))
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target party was not found.");
                    }

                    break;
                case "operation":
                    if (ReadOperationRow(connection, transaction, organizationId, targetId) is null)
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target operation was not found.");
                    }

                    break;
                case "user":
                case "resource":
                    break;
                default:
                    throw new OperationsValidationException(
                        $"Relation '{relationName}' has an unsupported target type.");
            }

            var key = $"{relationName}\u001f{targetType}\u001f{targetId}";
            if (!seen.Add(key))
            {
                throw new OperationsValidationException("relations contains a duplicate entry.");
            }

            values.Add(new RecordRelationRecord(relationName, targetType, targetId, targetTypeKey));
        }

        foreach (var definition in schema.Relations)
        {
            var count = values.Count(value =>
                string.Equals(value.RelationName, definition.Name, StringComparison.Ordinal));
            if (count > 1
                && !string.Equals(definition.Cardinality, "many", StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    $"Relation '{definition.Name}' allows at most one target.");
            }

            if (definition.Required && count == 0)
            {
                throw new OperationsValidationException(
                    $"Relation '{definition.Name}' is required.");
            }
        }

        return values;
    }

    private static RecordSnapshot BuildRecordSnapshot(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        RecordRecord record,
        IReadOnlyList<RecordRelationRecord>? suppliedRelations = null,
        IReadOnlyList<OperationsIndexEntry>? suppliedIndex = null)
    {
        var relations = suppliedRelations ?? ReadRecordRelations(
            connection,
            transaction,
            record.OrganizationId,
            record.RecordId);
        var index = suppliedIndex ?? ReadRecordIndex(
            connection,
            transaction,
            record.OrganizationId,
            record.RecordId);
        return new RecordSnapshot(record, relations, index);
    }

    private static IReadOnlyList<RecordRelationRecord> ReadRecordRelations(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string recordId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT relation_name, target_type, target_id, target_type_key
            FROM record_relations
            WHERE organization_id = $organization AND record_id = $record
            ORDER BY relation_name, target_type, target_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$record", recordId);
        using var reader = command.ExecuteReader();
        var relations = new List<RecordRelationRecord>();
        while (reader.Read())
        {
            relations.Add(new RecordRelationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return relations;
    }

    private static IReadOnlyList<OperationsIndexEntry> ReadRecordIndex(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string recordId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT field_name, value_text
            FROM record_index
            WHERE organization_id = $organization AND record_id = $record
            ORDER BY field_name;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$record", recordId);
        using var reader = command.ExecuteReader();
        var entries = new List<OperationsIndexEntry>();
        while (reader.Read())
        {
            entries.Add(new OperationsIndexEntry(reader.GetString(0), reader.GetString(1)));
        }

        return entries;
    }

    private static void ReplaceRecordRelations(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string recordId,
        IReadOnlyList<RecordRelationRecord> relations,
        DateTimeOffset now)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM record_relations
                WHERE organization_id = $organization AND record_id = $record;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$record", recordId);
            delete.ExecuteNonQuery();
        }

        foreach (var relation in relations)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO record_relations (
                    organization_id, record_id, relation_name, target_type,
                    target_id, target_type_key, created_at)
                VALUES (
                    $organization, $record, $relation, $targetType,
                    $targetId, $targetTypeKey, $created);
                """;
            Add(insert, "$organization", organizationId);
            Add(insert, "$record", recordId);
            Add(insert, "$relation", relation.RelationName);
            Add(insert, "$targetType", relation.TargetType);
            Add(insert, "$targetId", relation.TargetId);
            Add(insert, "$targetTypeKey", relation.TargetTypeKey);
            Add(insert, "$created", Timestamp(now));
            insert.ExecuteNonQuery();
        }
    }

    private static void ReplaceRecordIndex(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string recordId,
        IReadOnlyList<OperationsIndexEntry> index)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM record_index
                WHERE organization_id = $organization AND record_id = $record;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$record", recordId);
            delete.ExecuteNonQuery();
        }

        foreach (var entry in index)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO record_index (
                    organization_id, record_id, field_name, value_text)
                VALUES ($organization, $record, $field, $value);
                """;
            Add(insert, "$organization", organizationId);
            Add(insert, "$record", recordId);
            Add(insert, "$field", entry.FieldName);
            Add(insert, "$value", entry.Value);
            insert.ExecuteNonQuery();
        }
    }

    private static IReadOnlyList<OperationsIndexFilter> NormalizeRecordIndexFilters(
        IReadOnlyList<OperationsIndexFilter>? indexFilters)
    {
        if (indexFilters is null || indexFilters.Count == 0)
        {
            return [];
        }

        if (indexFilters.Count > MaxRecordIndexFilters)
        {
            throw new OperationsValidationException(
                $"At most {MaxRecordIndexFilters} indexed field filters are allowed.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<OperationsIndexFilter>();
        foreach (var filter in indexFilters)
        {
            if (filter is null)
            {
                throw new OperationsValidationException("Indexed field filter must not be null.");
            }

            var fieldName = filter.FieldName?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(fieldName, 64))
            {
                throw new OperationsValidationException(
                    "Indexed field names must be safe identifiers.");
            }

            if (!seen.Add(fieldName))
            {
                throw new OperationsValidationException(
                    "Each indexed field can only be filtered once.");
            }

            var value = filter.Value;
            if (value is null)
            {
                throw new OperationsValidationException("Indexed field filter value is required.");
            }

            if (value.Length > MaxIndexFilterValueLength)
            {
                throw new OperationsValidationException(
                    "Indexed field filter value is too long.");
            }

            normalized.Add(new OperationsIndexFilter(fieldName, value));
        }

        return normalized;
    }

    private static RecordRecord? ReadRecordRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string recordId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {RecordRowColumns}
            FROM records
            WHERE organization_id = $organization AND record_id = $record;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$record", recordId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    private static RecordRecord? ReadRecordRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId,
        string recordId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {RecordRowColumns}
            FROM records
            WHERE organization_id = $organization AND operation_id = $operation
              AND record_id = $record;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$operation", operationId);
        Add(command, "$record", recordId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    private static RecordRecord ReadRecord(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            ParseTimestamp(reader.GetString(8)),
            ParseTimestamp(reader.GetString(9)));

    private static bool RelationSetsEqual(
        IReadOnlyList<RecordRelationRecord> left,
        IReadOnlyList<RecordRelationRecord> right)
    {
        static string Key(RecordRelationRecord relation) =>
            $"{relation.RelationName}\u001f{relation.TargetType}\u001f{relation.TargetId}";
        return left.Select(Key).OrderBy(value => value, StringComparer.Ordinal)
            .SequenceEqual(
                right.Select(Key).OrderBy(value => value, StringComparer.Ordinal),
                StringComparer.Ordinal);
    }
}
