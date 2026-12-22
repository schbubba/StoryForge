using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string OperationRowColumns = """
        operation_id, organization_id, operation_type_key, operation_type_version,
        title, description, state, priority, coordinator_user_id, party_id,
        fields_json, outcome_code, cancellation_reason_code,
        created_at, updated_at, closed_at, cancelled_at
        """;

    public OperationRecord CreateOperation(
        string organizationId,
        string operationTypeKey,
        int? typeVersion,
        string? title,
        string? description,
        string? priority,
        string? coordinatorUserId,
        string? partyId,
        System.Text.Json.JsonElement? fields,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKey(operationTypeKey);
        var cleanTitle = RequireOperationTitle(title);
        var cleanDescription = OptionalText(description, 2000, "description");
        var cleanPriority = NormalizePriority(priority);
        var cleanCoordinator = OptionalIdentifier(coordinatorUserId, "coordinatorUserId");
        var cleanParty = OptionalIdentifier(partyId, "partyId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var definition = GetPublishedOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                operationTypeKey,
                typeVersion)
                ?? throw new OperationsValidationException(
                    $"Operation type '{operationTypeKey}' has no published version.");
            if (cleanParty is not null
                && !PartyExists(connection, transaction, organizationId, cleanParty))
            {
                throw new OperationsValidationException("partyId was not found in the organization.");
            }

            var payload = OperationsPayloadValidator.Validate(
                definition.Schema.Fields,
                fields,
                "fields");
            var operationId = OperationsIds.NewOperation();
            var state = definition.Schema.InitialState;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO operations (
                        operation_id, organization_id, operation_type_key, operation_type_version,
                        title, description, state, priority, coordinator_user_id, party_id,
                        fields_json, outcome_code, cancellation_reason_code,
                        created_at, updated_at, closed_at, cancelled_at)
                    VALUES (
                        $id, $organization, $typeKey, $typeVersion,
                        $title, $description, $state, $priority, $coordinator, $party,
                        $fields, NULL, NULL, $created, $updated, NULL, NULL);
                    """;
                Add(command, "$id", operationId);
                Add(command, "$organization", organizationId);
                Add(command, "$typeKey", operationTypeKey);
                Add(command, "$typeVersion", definition.Version);
                Add(command, "$title", cleanTitle);
                Add(command, "$description", cleanDescription);
                Add(command, "$state", state);
                Add(command, "$priority", cleanPriority);
                Add(command, "$coordinator", cleanCoordinator);
                Add(command, "$party", cleanParty);
                Add(command, "$fields", payload.Json);
                Add(command, "$created", Timestamp(now));
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.created",
                actor,
                "operation.created",
                new Dictionary<string, object?>
                {
                    ["operationTypeKey"] = operationTypeKey,
                    ["typeVersion"] = definition.Version,
                    ["state"] = state,
                },
                now);
            transaction.Commit();
            return new OperationRecord(
                operationId,
                organizationId,
                operationTypeKey,
                definition.Version,
                cleanTitle,
                cleanDescription,
                state,
                cleanPriority,
                cleanCoordinator,
                cleanParty,
                payload.Json,
                null,
                null,
                now,
                now,
                null,
                null);
        }
    }

    public OperationRecord? GetOperation(string organizationId, string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadOperationRow(connection, null, organizationId, operationId);
        }
    }

    public IReadOnlyList<OperationRecord> ListOperations(
        string organizationId,
        string? state = null,
        string? operationTypeKey = null,
        int limit = 50,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        if (state is not null)
        {
            RequireState(state, "state");
        }

        if (operationTypeKey is not null)
        {
            RequireTypeKey(operationTypeKey);
        }

        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {OperationRowColumns}
                FROM operations
                WHERE organization_id = $organization
                  AND ($state IS NULL OR state = $state)
                  AND ($typeKey IS NULL OR operation_type_key = $typeKey)
                ORDER BY updated_at DESC, operation_id
                LIMIT $limit OFFSET $offset;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$state", state);
            Add(command, "$typeKey", operationTypeKey);
            Add(command, "$limit", boundedLimit);
            Add(command, "$offset", boundedOffset);
            using var reader = command.ExecuteReader();
            var rows = new List<OperationRecord>();
            while (reader.Read())
            {
                rows.Add(ReadOperation(reader));
            }

            return rows;
        }
    }

    public OperationChangeResult? UpdateOperation(
        string organizationId,
        string operationId,
        OperationUpdateInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOperationRow(connection, transaction, organizationId, operationId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException(
                    "A closed or cancelled operation cannot be updated.");
            }

            var definition = GetOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            var changedFields = new List<string>();
            var title = current.Title;
            if (input.Title is not null)
            {
                var value = RequireOperationTitle(input.Title);
                if (!string.Equals(value, title, StringComparison.Ordinal))
                {
                    title = value;
                    changedFields.Add("title");
                }
            }

            var description = current.Description;
            if (input.Description is not null)
            {
                var value = OptionalText(input.Description, 2000, "description");
                if (!string.Equals(value, description, StringComparison.Ordinal))
                {
                    description = value;
                    changedFields.Add("description");
                }
            }

            var priority = current.Priority;
            if (input.Priority is not null)
            {
                var value = NormalizePriority(input.Priority);
                if (!string.Equals(value, priority, StringComparison.Ordinal))
                {
                    priority = value;
                    changedFields.Add("priority");
                }
            }

            var coordinator = current.CoordinatorUserId;
            if (input.CoordinatorUserId is not null)
            {
                var value = OptionalIdentifier(input.CoordinatorUserId, "coordinatorUserId");
                if (!string.Equals(value, coordinator, StringComparison.Ordinal))
                {
                    coordinator = value;
                    changedFields.Add("coordinatorUserId");
                }
            }

            var party = current.PartyId;
            if (input.PartyId is not null)
            {
                var value = OptionalIdentifier(input.PartyId, "partyId");
                if (value is not null
                    && !PartyExists(connection, transaction, organizationId, value))
                {
                    throw new OperationsValidationException("partyId was not found in the organization.");
                }

                if (!string.Equals(value, party, StringComparison.Ordinal))
                {
                    party = value;
                    changedFields.Add("partyId");
                }
            }

            var fieldsJson = current.FieldsJson;
            if (input.Fields is not null)
            {
                var payload = OperationsPayloadValidator.Validate(
                    definition.Schema.Fields,
                    input.Fields,
                    "fields");
                if (!OperationsPayloadValidator.JsonEquals(payload.Json, current.FieldsJson))
                {
                    fieldsJson = payload.Json;
                    changedFields.Add("fields");
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new OperationChangeResult(
                    current,
                    current,
                    [],
                    current.State,
                    current.State,
                    null,
                    false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations
                    SET title = $title, description = $description, priority = $priority,
                        coordinator_user_id = $coordinator, party_id = $party,
                        fields_json = $fields, updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $id;
                    """;
                Add(command, "$title", title);
                Add(command, "$description", description);
                Add(command, "$priority", priority);
                Add(command, "$coordinator", coordinator);
                Add(command, "$party", party);
                Add(command, "$fields", fieldsJson);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$id", operationId);
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.updated",
                actor,
                "operation.updated",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            var updated = new OperationRecord(
                current.OperationId,
                current.OrganizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion,
                title,
                description,
                current.State,
                priority,
                coordinator,
                party,
                fieldsJson,
                current.OutcomeCode,
                current.CancellationReasonCode,
                current.CreatedAt,
                now,
                current.ClosedAt,
                current.CancelledAt);
            return new OperationChangeResult(
                current,
                updated,
                changedFields,
                current.State,
                current.State,
                timelineId,
                true);
        }
    }

    public OperationChangeResult? TransitionOperation(
        string organizationId,
        string operationId,
        string? targetState,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var target = targetState?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(target, 64))
        {
            throw new OperationsValidationException("state is required and must be a safe identifier.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOperationRow(connection, transaction, organizationId, operationId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("A closed or cancelled operation cannot transition.");
            }

            if (target is OperationStates.Closed or OperationStates.Cancelled)
            {
                throw new OperationsConflictException(
                    "Use the close or cancel route to close or cancel an operation.");
            }

            var definition = GetOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            if (!definition.Schema.States.Contains(target, StringComparer.Ordinal))
            {
                throw new OperationsValidationException("state is not declared by the operation type.");
            }

            if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                || !allowed.Contains(target, StringComparer.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The operation cannot transition from '{current.State}' to '{target}'.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations
                    SET state = $state, updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $id;
                    """;
                Add(command, "$state", target);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$id", operationId);
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.state_changed",
                actor,
                "operation.updated",
                new Dictionary<string, object?>
                {
                    ["priorState"] = current.State,
                    ["newState"] = target,
                },
                now);
            transaction.Commit();
            var updated = current with { State = target, UpdatedAt = now };
            return new OperationChangeResult(
                current,
                updated,
                ["state"],
                current.State,
                target,
                timelineId,
                true);
        }
    }

    public OperationChangeResult? CloseOperation(
        string organizationId,
        string operationId,
        string? outcomeCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var outcome = OperationsDefinitionValidator.OptionalSafeToken(outcomeCode, "outcomeCode");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOperationRow(connection, transaction, organizationId, operationId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("The operation is already closed or cancelled.");
            }

            var definition = GetOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            if (!definition.Schema.States.Contains(OperationStates.Closed, StringComparer.Ordinal)
                || !definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                || !allowed.Contains(OperationStates.Closed, StringComparer.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The operation cannot close from state '{current.State}'.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations
                    SET state = $state, outcome_code = $outcome,
                        closed_at = $updated, updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $id;
                    """;
                Add(command, "$state", OperationStates.Closed);
                Add(command, "$outcome", outcome);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$id", operationId);
                command.ExecuteNonQuery();
            }

            var metadata = new Dictionary<string, object?>
            {
                ["priorState"] = current.State,
                ["state"] = OperationStates.Closed,
            };
            if (outcome is not null)
            {
                metadata["outcomeCode"] = outcome;
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.closed",
                actor,
                "operation.closed",
                metadata,
                now);
            transaction.Commit();
            var updated = current with
            {
                State = OperationStates.Closed,
                OutcomeCode = outcome,
                ClosedAt = now,
                UpdatedAt = now,
            };
            return new OperationChangeResult(
                current,
                updated,
                outcome is null ? ["state"] : ["state", "outcomeCode"],
                current.State,
                OperationStates.Closed,
                timelineId,
                true);
        }
    }

    public OperationChangeResult? CancelOperation(
        string organizationId,
        string operationId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var reason = reasonCode?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(reason, 64))
        {
            throw new OperationsValidationException("reasonCode is required and must be a safe identifier.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOperationRow(connection, transaction, organizationId, operationId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("The operation is already closed or cancelled.");
            }

            var definition = GetOperationTypeVersion(
                connection,
                transaction,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            if (!definition.Schema.States.Contains(OperationStates.Cancelled, StringComparer.Ordinal)
                || !definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                || !allowed.Contains(OperationStates.Cancelled, StringComparer.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The operation cannot cancel from state '{current.State}'.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations
                    SET state = $state, cancellation_reason_code = $reason,
                        cancelled_at = $updated, updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $id;
                    """;
                Add(command, "$state", OperationStates.Cancelled);
                Add(command, "$reason", reason);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$id", operationId);
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.cancelled",
                actor,
                "operation.cancelled",
                new Dictionary<string, object?>
                {
                    ["priorState"] = current.State,
                    ["reasonCode"] = reason,
                },
                now);
            transaction.Commit();
            var updated = current with
            {
                State = OperationStates.Cancelled,
                CancellationReasonCode = reason,
                CancelledAt = now,
                UpdatedAt = now,
            };
            return new OperationChangeResult(
                current,
                updated,
                ["state", "cancellationReasonCode"],
                current.State,
                OperationStates.Cancelled,
                timelineId,
                true);
        }
    }

    public void RestoreOperation(OperationRecord previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations
                    SET operation_type_key = $typeKey,
                        operation_type_version = $typeVersion,
                        title = $title, description = $description, state = $state,
                        priority = $priority, coordinator_user_id = $coordinator,
                        party_id = $party, fields_json = $fields,
                        outcome_code = $outcome,
                        cancellation_reason_code = $cancellationReason,
                        created_at = $created, updated_at = $updated,
                        closed_at = $closed, cancelled_at = $cancelled
                    WHERE organization_id = $organization AND operation_id = $id;
                    """;
                Add(command, "$typeKey", previous.OperationTypeKey);
                Add(command, "$typeVersion", previous.OperationTypeVersion);
                Add(command, "$title", previous.Title);
                Add(command, "$description", previous.Description);
                Add(command, "$state", previous.State);
                Add(command, "$priority", previous.Priority);
                Add(command, "$coordinator", previous.CoordinatorUserId);
                Add(command, "$party", previous.PartyId);
                Add(command, "$fields", previous.FieldsJson);
                Add(command, "$outcome", previous.OutcomeCode);
                Add(command, "$cancellationReason", previous.CancellationReasonCode);
                Add(command, "$created", Timestamp(previous.CreatedAt));
                Add(command, "$updated", Timestamp(previous.UpdatedAt));
                Add(command, "$closed", previous.ClosedAt is null ? null : Timestamp(previous.ClosedAt.Value));
                Add(command, "$cancelled", previous.CancelledAt is null ? null : Timestamp(previous.CancelledAt.Value));
                Add(command, "$organization", previous.OrganizationId);
                Add(command, "$id", previous.OperationId);
                command.ExecuteNonQuery();
            }

            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, previous.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    public void DeleteCreatedOperation(string organizationId, string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var timeline = connection.CreateCommand())
            {
                timeline.Transaction = transaction;
                timeline.CommandText = """
                    DELETE FROM operation_timeline
                    WHERE organization_id = $organization AND operation_id = $operation;
                    """;
                Add(timeline, "$organization", organizationId);
                Add(timeline, "$operation", operationId);
                timeline.ExecuteNonQuery();
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM operations
                    WHERE organization_id = $organization AND operation_id = $operation;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operationId);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    private static OperationRecord? ReadOperationRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {OperationRowColumns}
            FROM operations
            WHERE organization_id = $organization AND operation_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", operationId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOperation(reader) : null;
    }

    private static OperationRecord ReadOperation(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            ParseTimestamp(reader.GetString(13)),
            ParseTimestamp(reader.GetString(14)),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)));

    private static string RequireOperationTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200)
        {
            throw new OperationsValidationException(
                "title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string NormalizePriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? OperationPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!OperationPriorities.IsValid(priority))
        {
            throw new OperationsValidationException(
                "priority must be low, normal, high or urgent.");
        }

        return priority;
    }

    private static string? OptionalText(string? value, int maxLength, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Contains('\0'))
        {
            throw new OperationsValidationException($"{name} must be at most {maxLength} characters.");
        }

        return text;
    }

    private static string? OptionalIdentifier(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text;
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static void RequireState(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 64))
        {
            throw new OperationsValidationException($"{name} must be a safe state identifier.");
        }
    }

    private static void EnsureExpectedUpdatedAt(
        DateTimeOffset current,
        DateTimeOffset? expected)
    {
        if (expected is not null && current != expected.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The resource changed since it was read. Reload and try again.");
        }
    }
}
