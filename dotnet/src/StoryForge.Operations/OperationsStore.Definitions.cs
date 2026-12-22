using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public OperationTypeVersionRecord CreateOperationTypeDraft(
        string organizationId,
        OperationTypeDefinitionDraft draft,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var normalized = OperationsDefinitionValidator.NormalizeOperationType(draft);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var version = NextDraftVersion(
                connection,
                transaction,
                "operation_type_versions",
                organizationId,
                normalized.TypeKey);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO operation_type_versions (
                    organization_id, type_key, version, label, description, schema_json,
                    state, created_at, updated_at, published_at, disabled_at)
                VALUES (
                    $organization, $typeKey, $version, $label, $description, $schema,
                    'draft', $created, $updated, NULL, NULL);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$typeKey", normalized.TypeKey);
            Add(command, "$version", version);
            Add(command, "$label", normalized.Label);
            Add(command, "$description", normalized.Description);
            Add(command, "$schema", JsonSerializer.Serialize(normalized.Schema, OperationsJson.Options));
            Add(command, "$created", Timestamp(now));
            Add(command, "$updated", Timestamp(now));
            command.ExecuteNonQuery();
            transaction.Commit();
            return new OperationTypeVersionRecord(
                organizationId,
                normalized.TypeKey,
                version,
                normalized.Label,
                normalized.Description,
                normalized.Schema,
                OperationsDefinitionStates.Draft,
                now,
                now,
                null,
                null);
        }
    }

    public RecordTypeVersionRecord CreateRecordTypeDraft(
        string organizationId,
        RecordTypeDefinitionDraft draft,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var normalized = OperationsDefinitionValidator.NormalizeRecordType(draft);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var version = NextDraftVersion(
                connection,
                transaction,
                "record_type_versions",
                organizationId,
                normalized.TypeKey);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO record_type_versions (
                    organization_id, type_key, version, label, description, schema_json,
                    state, created_at, updated_at, published_at, disabled_at)
                VALUES (
                    $organization, $typeKey, $version, $label, $description, $schema,
                    'draft', $created, $updated, NULL, NULL);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$typeKey", normalized.TypeKey);
            Add(command, "$version", version);
            Add(command, "$label", normalized.Label);
            Add(command, "$description", normalized.Description);
            Add(command, "$schema", JsonSerializer.Serialize(normalized.Schema, OperationsJson.Options));
            Add(command, "$created", Timestamp(now));
            Add(command, "$updated", Timestamp(now));
            command.ExecuteNonQuery();
            transaction.Commit();
            return new RecordTypeVersionRecord(
                organizationId,
                normalized.TypeKey,
                version,
                normalized.Label,
                normalized.Description,
                normalized.Schema,
                OperationsDefinitionStates.Draft,
                now,
                now,
                null,
                null);
        }
    }

    public OperationTypeVersionRecord? PublishOperationType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var published = PublishDefinition(
                connection,
                transaction,
                "operation_type_versions",
                organizationId,
                typeKey,
                version,
                now,
                out _);
            if (published is null)
            {
                transaction.Commit();
                return null;
            }

            var record = GetOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                typeKey,
                published.Value.Version);
            transaction.Commit();
            return record;
        }
    }

    public RecordTypeVersionRecord? PublishRecordType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var published = PublishDefinition(
                connection,
                transaction,
                "record_type_versions",
                organizationId,
                typeKey,
                version,
                now,
                out _);
            if (published is null)
            {
                transaction.Commit();
                return null;
            }

            var record = GetRecordTypeVersion(
                connection,
                transaction,
                organizationId,
                typeKey,
                published.Value.Version);
            transaction.Commit();
            return record;
        }
    }

    public OperationTypeVersionRecord? DisableOperationType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var disabled = DisableDefinition(
                connection,
                transaction,
                "operation_type_versions",
                organizationId,
                typeKey,
                version,
                now);
            if (disabled is null)
            {
                transaction.Commit();
                return null;
            }

            var record = GetOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                typeKey,
                disabled.Value.Version);
            transaction.Commit();
            return record;
        }
    }

    public RecordTypeVersionRecord? DisableRecordType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var disabled = DisableDefinition(
                connection,
                transaction,
                "record_type_versions",
                organizationId,
                typeKey,
                version,
                now);
            if (disabled is null)
            {
                transaction.Commit();
                return null;
            }

            var record = GetRecordTypeVersion(
                connection,
                transaction,
                organizationId,
                typeKey,
                disabled.Value.Version);
            transaction.Commit();
            return record;
        }
    }

    public IReadOnlyList<DefinitionVersionSummary> ListOperationTypes(
        string organizationId,
        string? state = null) =>
        ListDefinitions("operation_type_versions", OperationsDefinitionKinds.OperationType,
            organizationId, state);

    public IReadOnlyList<DefinitionVersionSummary> ListRecordTypes(
        string organizationId,
        string? state = null) =>
        ListDefinitions("record_type_versions", OperationsDefinitionKinds.RecordType,
            organizationId, state);

    public OperationTypeVersionRecord? GetOperationType(
        string organizationId,
        string typeKey,
        int? version = null)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        lock (_gate)
        {
            using var connection = Open();
            return GetOperationTypeVersion(
                connection,
                null,
                organizationId,
                typeKey,
                version);
        }
    }

    public RecordTypeVersionRecord? GetRecordType(
        string organizationId,
        string typeKey,
        int? version = null)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        lock (_gate)
        {
            using var connection = Open();
            return GetRecordTypeVersion(
                connection,
                null,
                organizationId,
                typeKey,
                version);
        }
    }

    public bool DeleteDefinitionVersion(
        string organizationId,
        string definitionKind,
        string typeKey,
        int version)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        if (!OperationsDefinitionKinds.IsValid(definitionKind))
        {
            throw new ArgumentException("Unsupported definition kind.");
        }

        var table = TableFor(definitionKind);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                DELETE FROM {table}
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version AND state = 'draft';
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$typeKey", typeKey);
            Add(command, "$version", version);
            var deleted = command.ExecuteNonQuery();
            transaction.Commit();
            return deleted > 0;
        }
    }

    public void RestoreDefinitionState(
        string organizationId,
        string definitionKind,
        string typeKey,
        int version,
        string state,
        DateTimeOffset updatedAt,
        DateTimeOffset? publishedAt,
        DateTimeOffset? disabledAt)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(typeKey);
        if (!OperationsDefinitionKinds.IsValid(definitionKind)
            || !IsDefinitionState(state))
        {
            throw new ArgumentException("Unsupported definition state.");
        }

        var table = TableFor(definitionKind);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                UPDATE {table}
                SET state = $state, updated_at = $updated,
                    published_at = $published, disabled_at = $disabled
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version;
                """;
            Add(command, "$state", state);
            Add(command, "$updated", Timestamp(updatedAt));
            Add(command, "$published", publishedAt is null ? null : Timestamp(publishedAt.Value));
            Add(command, "$disabled", disabledAt is null ? null : Timestamp(disabledAt.Value));
            Add(command, "$organization", organizationId);
            Add(command, "$typeKey", typeKey);
            Add(command, "$version", version);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    private static int NextDraftVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string organizationId,
        string typeKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT version, state FROM {table}
            WHERE organization_id = $organization AND type_key = $typeKey
            ORDER BY version DESC LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return 1;
        }

        var latestVersion = reader.GetInt32(0);
        var latestState = reader.GetString(1);
        if (string.Equals(latestState, OperationsDefinitionStates.Draft, StringComparison.Ordinal))
        {
            throw new OperationsConflictException(
                "A draft version already exists. Publish or disable it before creating a new version.");
        }

        return latestVersion + 1;
    }

    private static (int Version, string State)? PublishDefinition(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now,
        out string priorState)
    {
        priorState = string.Empty;
        var current = SelectDefinitionState(connection, transaction, table,
            organizationId, typeKey, version);
        if (current is null)
        {
            return null;
        }

        if (!string.Equals(current.Value.State, OperationsDefinitionStates.Draft, StringComparison.Ordinal))
        {
            throw new OperationsConflictException(
                "Only a draft definition version can be published.");
        }

        priorState = current.Value.State;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            UPDATE {table}
            SET state = 'published', updated_at = $updated, published_at = $updated
            WHERE organization_id = $organization AND type_key = $typeKey
              AND version = $version AND state = 'draft';
            """;
        Add(command, "$updated", Timestamp(now));
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        Add(command, "$version", current.Value.Version);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new OperationsConflictException(
                "The definition version changed before it could be published.");
        }

        return (current.Value.Version, OperationsDefinitionStates.Published);
    }

    private static (int Version, string State)? DisableDefinition(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        var current = SelectDefinitionState(connection, transaction, table,
            organizationId, typeKey, version);
        if (current is null)
        {
            return null;
        }

        if (!string.Equals(current.Value.State, OperationsDefinitionStates.Published, StringComparison.Ordinal))
        {
            throw new OperationsConflictException(
                "Only a published definition version can be disabled.");
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            UPDATE {table}
            SET state = 'disabled', updated_at = $updated, disabled_at = $updated
            WHERE organization_id = $organization AND type_key = $typeKey
              AND version = $version AND state = 'published';
            """;
        Add(command, "$updated", Timestamp(now));
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        Add(command, "$version", current.Value.Version);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new OperationsConflictException(
                "The definition version changed before it could be disabled.");
        }

        return (current.Value.Version, OperationsDefinitionStates.Disabled);
    }

    private static (int Version, string State)? SelectDefinitionState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string organizationId,
        string typeKey,
        int? version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = version is null
            ? $"""
                SELECT version, state FROM {table}
                WHERE organization_id = $organization AND type_key = $typeKey
                ORDER BY version DESC LIMIT 1;
                """
            : $"""
                SELECT version, state FROM {table}
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version;
                """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        if (version is not null)
        {
            Add(command, "$version", version.Value);
        }

        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt32(0), reader.GetString(1))
            : null;
    }

    private IReadOnlyList<DefinitionVersionSummary> ListDefinitions(
        string table,
        string definitionKind,
        string organizationId,
        string? state)
    {
        RequireOrganization(organizationId);
        if (state is not null
            && !IsDefinitionState(state))
        {
            throw new OperationsValidationException("state must be draft, published or disabled.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT organization_id, type_key, version, label, description, state,
                       created_at, updated_at, published_at, disabled_at
                FROM {table}
                WHERE organization_id = $organization
                  AND ($state IS NULL OR state = $state)
                ORDER BY type_key, version DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$state", state);
            using var reader = command.ExecuteReader();
            var rows = new List<DefinitionVersionSummary>();
            while (reader.Read())
            {
                rows.Add(new DefinitionVersionSummary(
                    reader.GetString(0),
                    definitionKind,
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    ParseTimestamp(reader.GetString(6)),
                    ParseTimestamp(reader.GetString(7)),
                    reader.IsDBNull(8) ? null : ParseTimestamp(reader.GetString(8)),
                    reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9))));
            }

            return rows;
        }
    }

    internal OperationTypeVersionRecord? GetOperationTypeVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string typeKey,
        int? version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = version is null
            ? """
                SELECT organization_id, type_key, version, label, description, schema_json,
                       state, created_at, updated_at, published_at, disabled_at
                FROM operation_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                ORDER BY version DESC LIMIT 1;
                """
            : """
                SELECT organization_id, type_key, version, label, description, schema_json,
                       state, created_at, updated_at, published_at, disabled_at
                FROM operation_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version;
                """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        if (version is not null)
        {
            Add(command, "$version", version.Value);
        }

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var schema = JsonSerializer.Deserialize<OperationTypeDefinitionSchema>(
            reader.GetString(5),
            OperationsJson.Options)
            ?? throw new InvalidOperationException("Stored operation type schema is invalid.");
        return new OperationTypeVersionRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            schema,
            reader.GetString(6),
            ParseTimestamp(reader.GetString(7)),
            ParseTimestamp(reader.GetString(8)),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)));
    }

    internal RecordTypeVersionRecord? GetRecordTypeVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string typeKey,
        int? version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = version is null
            ? """
                SELECT organization_id, type_key, version, label, description, schema_json,
                       state, created_at, updated_at, published_at, disabled_at
                FROM record_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                ORDER BY version DESC LIMIT 1;
                """
            : """
                SELECT organization_id, type_key, version, label, description, schema_json,
                       state, created_at, updated_at, published_at, disabled_at
                FROM record_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version;
                """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        if (version is not null)
        {
            Add(command, "$version", version.Value);
        }

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var schema = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
            reader.GetString(5),
            OperationsJson.Options)
            ?? throw new InvalidOperationException("Stored record type schema is invalid.");
        return new RecordTypeVersionRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            schema,
            reader.GetString(6),
            ParseTimestamp(reader.GetString(7)),
            ParseTimestamp(reader.GetString(8)),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)));
    }

    internal OperationTypeVersionRecord? GetPublishedOperationTypeVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string typeKey,
        int? version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = version is null
            ? """
                SELECT version FROM operation_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND state = 'published'
                ORDER BY version DESC LIMIT 1;
                """
            : """
                SELECT version FROM operation_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version AND state = 'published';
                """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        if (version is not null)
        {
            Add(command, "$version", version.Value);
        }

        var selected = command.ExecuteScalar();
        if (selected is null || selected is DBNull)
        {
            return null;
        }

        return GetOperationTypeVersion(
            connection,
            transaction,
            organizationId,
            typeKey,
            Convert.ToInt32(selected, System.Globalization.CultureInfo.InvariantCulture));
    }

    internal RecordTypeVersionRecord? GetPublishedRecordTypeVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string typeKey,
        int? version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = version is null
            ? """
                SELECT version FROM record_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND state = 'published'
                ORDER BY version DESC LIMIT 1;
                """
            : """
                SELECT version FROM record_type_versions
                WHERE organization_id = $organization AND type_key = $typeKey
                  AND version = $version AND state = 'published';
                """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", typeKey);
        if (version is not null)
        {
            Add(command, "$version", version.Value);
        }

        var selected = command.ExecuteScalar();
        if (selected is null || selected is DBNull)
        {
            return null;
        }

        return GetRecordTypeVersion(
            connection,
            transaction,
            organizationId,
            typeKey,
            Convert.ToInt32(selected, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string TableFor(string definitionKind) =>
        definitionKind switch
        {
            OperationsDefinitionKinds.OperationType => "operation_type_versions",
            OperationsDefinitionKinds.RecordType => "record_type_versions",
            _ => throw new ArgumentException("Unsupported definition kind."),
        };

    private static bool IsDefinitionState(string state) =>
        state is OperationsDefinitionStates.Draft
            or OperationsDefinitionStates.Published
            or OperationsDefinitionStates.Disabled;

    private static void RequireTypeKey(string? value)
    {
        if (!OperationsDefinitionValidator.IsTypeKey(value))
        {
            throw new ArgumentException("typeKey is not a valid definition type key.", nameof(value));
        }
    }
}
