using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string CommitmentRowColumns = """
        commitment_id, organization_id, operation_id, kind, title,
        due_at, service_window_start, service_window_end, time_zone,
        responsible_party_id, state, created_at, updated_at,
        fulfilled_at, cancelled_at, cancellation_reason_code
        """;

    public CommitmentChangeResult? CreateCommitment(
        string organizationId,
        string operationId,
        string? kind,
        string? title,
        DateTimeOffset? dueAt,
        DateTimeOffset? serviceWindowStart,
        DateTimeOffset? serviceWindowEnd,
        string? timeZone,
        string? responsiblePartyId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var cleanKind = kind?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanKind, 64))
        {
            throw new OperationsValidationException(
                "kind is required and must be a safe identifier.");
        }

        var cleanTitle = OptionalText(title, 200, "title");
        var (cleanDue, cleanStart, cleanEnd) = NormalizeCommitmentDue(
            dueAt,
            serviceWindowStart,
            serviceWindowEnd);
        var cleanZone = RequireTimeZone(timeZone);
        var cleanParty = OptionalIdentifier(responsiblePartyId, "responsiblePartyId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadOperationRow(connection, transaction, organizationId, operationId) is null)
            {
                return null;
            }

            if (cleanParty is not null
                && !PartyExists(connection, transaction, organizationId, cleanParty))
            {
                throw new OperationsValidationException(
                    "responsiblePartyId was not found in the organization.");
            }

            var commitmentId = OperationsIds.NewCommitment();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO commitments (
                        commitment_id, organization_id, operation_id, kind, title,
                        due_at, service_window_start, service_window_end, time_zone,
                        responsible_party_id, state, created_at, updated_at,
                        fulfilled_at, cancelled_at, cancellation_reason_code)
                    VALUES (
                        $commitment, $organization, $operation, $kind, $title,
                        $due, $start, $end, $zone, $party, $state, $created, $updated,
                        NULL, NULL, NULL);
                    """;
                Add(command, "$commitment", commitmentId);
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operationId);
                Add(command, "$kind", cleanKind);
                Add(command, "$title", cleanTitle);
                Add(command, "$due", cleanDue is null ? null : Timestamp(cleanDue.Value));
                Add(command, "$start", cleanStart is null ? null : Timestamp(cleanStart.Value));
                Add(command, "$end", cleanEnd is null ? null : Timestamp(cleanEnd.Value));
                Add(command, "$zone", cleanZone);
                Add(command, "$party", cleanParty);
                Add(command, "$state", CommitmentStates.Promised);
                Add(command, "$created", Timestamp(now));
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.created",
                actor,
                "commitment.created",
                new Dictionary<string, object?>
                {
                    ["kind"] = cleanKind,
                    ["state"] = CommitmentStates.Promised,
                },
                now);
            transaction.Commit();
            var record = new CommitmentRecord(
                commitmentId,
                organizationId,
                operationId,
                cleanKind,
                cleanTitle,
                cleanDue,
                cleanStart,
                cleanEnd,
                cleanZone,
                cleanParty,
                CommitmentStates.Promised,
                now,
                now,
                null,
                null,
                null);
            return new CommitmentChangeResult(record, record, timelineId, true);
        }
    }

    public CommitmentRecord? GetCommitment(
        string organizationId,
        string operationId,
        string commitmentId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadCommitmentRow(
                connection,
                null,
                organizationId,
                operationId,
                commitmentId);
        }
    }

    public IReadOnlyList<CommitmentRecord> ListCommitments(
        string organizationId,
        string operationId,
        string? state = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        if (state is not null)
        {
            RequireState(state, "state");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {CommitmentRowColumns}
                FROM commitments
                WHERE organization_id = $organization AND operation_id = $operation
                  AND ($state IS NULL OR state = $state)
                ORDER BY created_at, commitment_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            Add(command, "$state", state);
            using var reader = command.ExecuteReader();
            var rows = new List<CommitmentRecord>();
            while (reader.Read())
            {
                rows.Add(ReadCommitment(reader));
            }

            return rows;
        }
    }

    public CommitmentChangeResult? ChangeCommitmentDue(
        string organizationId,
        string operationId,
        string commitmentId,
        CommitmentDueInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCommitmentRow(
                connection,
                transaction,
                organizationId,
                operationId,
                commitmentId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (CommitmentStates.IsTerminal(current.State))
            {
                throw new OperationsConflictException(
                    "A fulfilled or cancelled commitment cannot change its due terms.");
            }

            DateTimeOffset? cleanDue;
            DateTimeOffset? cleanStart;
            DateTimeOffset? cleanEnd;
            if (input.DueAt is null
                && input.ServiceWindowStart is null
                && input.ServiceWindowEnd is null)
            {
                cleanDue = current.DueAt;
                cleanStart = current.ServiceWindowStart;
                cleanEnd = current.ServiceWindowEnd;
            }
            else
            {
                (cleanDue, cleanStart, cleanEnd) = NormalizeCommitmentDue(
                    input.DueAt,
                    input.ServiceWindowStart,
                    input.ServiceWindowEnd);
            }

            var zone = input.TimeZone is null
                ? current.TimeZone
                : RequireTimeZone(input.TimeZone);
            var changedFields = new List<string>();
            if (!DatesEqual(current.DueAt, cleanDue))
            {
                changedFields.Add("dueAt");
            }

            if (!DatesEqual(current.ServiceWindowStart, cleanStart))
            {
                changedFields.Add("serviceWindowStart");
            }

            if (!DatesEqual(current.ServiceWindowEnd, cleanEnd))
            {
                changedFields.Add("serviceWindowEnd");
            }

            if (!string.Equals(current.TimeZone, zone, StringComparison.Ordinal))
            {
                changedFields.Add("timeZone");
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new CommitmentChangeResult(current, current, string.Empty, false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE commitments
                    SET due_at = $due, service_window_start = $start,
                        service_window_end = $end, time_zone = $zone,
                        updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $operation
                      AND commitment_id = $commitment;
                    """;
                Add(command, "$due", cleanDue is null ? null : Timestamp(cleanDue.Value));
                Add(command, "$start", cleanStart is null ? null : Timestamp(cleanStart.Value));
                Add(command, "$end", cleanEnd is null ? null : Timestamp(cleanEnd.Value));
                Add(command, "$zone", zone);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operationId);
                Add(command, "$commitment", commitmentId);
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.due_changed",
                actor,
                "commitment.due_changed",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            var updated = current with
            {
                DueAt = cleanDue,
                ServiceWindowStart = cleanStart,
                ServiceWindowEnd = cleanEnd,
                TimeZone = zone,
                UpdatedAt = now,
            };
            return new CommitmentChangeResult(current, updated, timelineId, true);
        }
    }

    public CommitmentChangeResult? FulfillCommitment(
        string organizationId,
        string operationId,
        string commitmentId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCommitmentRow(
                connection,
                transaction,
                organizationId,
                operationId,
                commitmentId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (CommitmentStates.IsTerminal(current.State))
            {
                throw new OperationsConflictException(
                    "The commitment is already fulfilled or cancelled.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE commitments
                    SET state = 'fulfilled', fulfilled_at = $updated, updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $operation
                      AND commitment_id = $commitment;
                    """;
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operationId);
                Add(command, "$commitment", commitmentId);
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.fulfilled",
                actor,
                "commitment.fulfilled",
                new Dictionary<string, object?>
                {
                    ["priorState"] = current.State,
                    ["state"] = CommitmentStates.Fulfilled,
                },
                now);
            transaction.Commit();
            var updated = current with
            {
                State = CommitmentStates.Fulfilled,
                FulfilledAt = now,
                UpdatedAt = now,
            };
            return new CommitmentChangeResult(current, updated, timelineId, true);
        }
    }

    public CommitmentChangeResult? CancelCommitment(
        string organizationId,
        string operationId,
        string commitmentId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        var reason = OperationsDefinitionValidator.OptionalSafeToken(reasonCode, "reasonCode");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCommitmentRow(
                connection,
                transaction,
                organizationId,
                operationId,
                commitmentId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (CommitmentStates.IsTerminal(current.State))
            {
                throw new OperationsConflictException(
                    "The commitment is already fulfilled or cancelled.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE commitments
                    SET state = 'cancelled', cancelled_at = $updated,
                        cancellation_reason_code = $reason, updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $operation
                      AND commitment_id = $commitment;
                    """;
                Add(command, "$reason", reason);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operationId);
                Add(command, "$commitment", commitmentId);
                command.ExecuteNonQuery();
            }

            var metadata = new Dictionary<string, object?>
            {
                ["priorState"] = current.State,
                ["state"] = CommitmentStates.Cancelled,
            };
            if (reason is not null)
            {
                metadata["reasonCode"] = reason;
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.cancelled",
                actor,
                "commitment.cancelled",
                metadata,
                now);
            transaction.Commit();
            var updated = current with
            {
                State = CommitmentStates.Cancelled,
                CancelledAt = now,
                CancellationReasonCode = reason,
                UpdatedAt = now,
            };
            return new CommitmentChangeResult(current, updated, timelineId, true);
        }
    }

    private static (DateTimeOffset? Due, DateTimeOffset? Start, DateTimeOffset? End)
        NormalizeCommitmentDue(
            DateTimeOffset? dueAt,
            DateTimeOffset? serviceWindowStart,
            DateTimeOffset? serviceWindowEnd)
    {
        var hasDue = dueAt is not null;
        var hasStart = serviceWindowStart is not null;
        var hasEnd = serviceWindowEnd is not null;
        if (hasDue && (hasStart || hasEnd))
        {
            throw new OperationsValidationException(
                "Provide dueAt or a service window, not both.");
        }

        if (!hasDue && (!hasStart || !hasEnd))
        {
            throw new OperationsValidationException(
                "Provide dueAt or both serviceWindowStart and serviceWindowEnd.");
        }

        if (hasStart && hasEnd && serviceWindowEnd!.Value <= serviceWindowStart!.Value)
        {
            throw new OperationsValidationException(
                "serviceWindowEnd must be later than serviceWindowStart.");
        }

        return (
            dueAt?.ToUniversalTime(),
            serviceWindowStart?.ToUniversalTime(),
            serviceWindowEnd?.ToUniversalTime());
    }

    private static string RequireTimeZone(string? value)
    {
        var zone = OperationsDefinitionValidator.NormalizeTimeZone(value);
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        catch (Exception exception) when (
            exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new OperationsValidationException("timeZone is not a known time zone.");
        }

        return zone;
    }

    private static bool DatesEqual(DateTimeOffset? left, DateTimeOffset? right) =>
        left is null ? right is null : right is not null && left.Value == right.Value;

    private static CommitmentRecord? ReadCommitmentRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId,
        string commitmentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CommitmentRowColumns}
            FROM commitments
            WHERE organization_id = $organization AND operation_id = $operation
              AND commitment_id = $commitment;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$operation", operationId);
        Add(command, "$commitment", commitmentId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCommitment(reader) : null;
    }

    private static CommitmentRecord ReadCommitment(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)),
            reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6)),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : ParseTimestamp(reader.GetString(13)),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)),
            reader.IsDBNull(15) ? null : reader.GetString(15));
}
