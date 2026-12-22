using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string CommitmentRowColumns = """
        commitment_id, organization_id, operation_id, kind, title,
        due_at, service_window_start, service_window_end, time_zone,
        responsible_party_id, state, created_at, updated_at,
        fulfilled_at, cancelled_at, cancellation_reason_code,
        calendar_id, deadline_kind, deadline_amount, deadline_anchor_at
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
        DateTimeOffset now,
        string? calendarId = null,
        string? deadlineKind = null,
        int? deadlineAmount = null)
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
        var cleanParty = OptionalIdentifier(responsiblePartyId, "responsiblePartyId");
        var cleanCalendarId = OptionalIdentifier(calendarId, "calendarId");
        var requestedDeadlineKind = deadlineKind is null
            ? CommitmentDeadlineKinds.Fixed
            : NormalizeDeadlineKind(deadlineKind);
        if (requestedDeadlineKind is CommitmentDeadlineKinds.Fixed
            && deadlineAmount is not null)
        {
            throw new OperationsValidationException(
                "deadlineAmount requires deadlineKind business_days or business_hours.");
        }

        var businessDeadline = requestedDeadlineKind is not CommitmentDeadlineKinds.Fixed;
        if (businessDeadline)
        {
            if (dueAt is not null || serviceWindowStart is not null || serviceWindowEnd is not null)
            {
                throw new OperationsValidationException(
                    "Provide dueAt, a service window, or a business deadline, not more than one.");
            }

            if (cleanCalendarId is null)
            {
                throw new OperationsValidationException(
                    "calendarId is required when deadlineKind is business_days or business_hours.");
            }

            RequireDeadlineAmount(deadlineAmount, requestedDeadlineKind);
        }
        else if (deadlineKind is not null
                 && !string.Equals(deadlineKind.Trim(), CommitmentDeadlineKinds.Fixed, StringComparison.OrdinalIgnoreCase))
        {
            throw new OperationsValidationException(
                "deadlineKind must be fixed, business_days or business_hours.");
        }

        var (fixedDue, fixedStart, fixedEnd) = businessDeadline
            ? (null, null, null)
            : NormalizeCommitmentDue(dueAt, serviceWindowStart, serviceWindowEnd);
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

            var calendar = cleanCalendarId is null
                ? null
                : LoadCalendarRow(connection, transaction, organizationId, cleanCalendarId)
                    ?? throw new OperationsValidationException(
                        "calendarId was not found in the organization.");
            string cleanZone;
            if (calendar is not null)
            {
                cleanZone = string.IsNullOrWhiteSpace(timeZone)
                    ? calendar.TimeZone
                    : RequireIanaTimeZone(timeZone);
                if (!string.Equals(cleanZone, calendar.TimeZone, StringComparison.Ordinal))
                {
                    throw new OperationsValidationException(
                        "timeZone must match the governing calendar timeZone when calendarId is supplied.");
                }
            }
            else
            {
                cleanZone = RequireIanaTimeZone(timeZone);
            }

            DateTimeOffset? cleanDue = fixedDue;
            var cleanStart = fixedStart;
            var cleanEnd = fixedEnd;
            var cleanDeadlineAmount = businessDeadline ? deadlineAmount : null;
            DateTimeOffset? cleanAnchor = null;
            if (businessDeadline)
            {
                cleanAnchor = now.ToUniversalTime();
                cleanDue = ComputeBusinessDeadline(
                    calendar!,
                    cleanAnchor.Value,
                    requestedDeadlineKind,
                    cleanDeadlineAmount!.Value);
            }
            else if (calendar is not null && cleanStart is not null && cleanEnd is not null
                     && !OperationsCalendarResolver.IsWindowWithinOpenHours(
                         calendar, cleanStart.Value, cleanEnd.Value))
            {
                throw new OperationsValidationException(
                    "serviceWindowStart and serviceWindowEnd must fall inside one open window of the governing calendar.");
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
                        fulfilled_at, cancelled_at, cancellation_reason_code,
                        calendar_id, deadline_kind, deadline_amount, deadline_anchor_at)
                    VALUES (
                        $commitment, $organization, $operation, $kind, $title,
                        $due, $start, $end, $zone, $party, $state, $created, $updated,
                        NULL, NULL, NULL,
                        $calendar, $deadlineKind, $deadlineAmount, $deadlineAnchor);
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
                Add(command, "$calendar", cleanCalendarId);
                Add(command, "$deadlineKind", requestedDeadlineKind);
                Add(command, "$deadlineAmount", cleanDeadlineAmount);
                Add(command, "$deadlineAnchor", cleanAnchor is null ? null : Timestamp(cleanAnchor.Value));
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
                null,
                cleanCalendarId,
                requestedDeadlineKind,
                cleanDeadlineAmount,
                cleanAnchor,
                businessDeadline ? cleanDue : null,
                null);
            record = EnrichCommitment(connection, transaction, record);
            transaction.Commit();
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
            var record = ReadCommitmentRow(
                connection,
                null,
                organizationId,
                operationId,
                commitmentId);
            return record is null
                ? null
                : EnrichCommitment(connection, null, record);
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

            reader.Close();
            return rows
                .Select(item => EnrichCommitment(connection, null, item))
                .ToArray();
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
        var inputDueProvided = input.DueAt is not null
            || input.ServiceWindowStart is not null
            || input.ServiceWindowEnd is not null;
        var requestedKind = input.DeadlineKind is null
            ? null
            : NormalizeDeadlineKind(input.DeadlineKind);
        var inputDeadlineProvided = input.DeadlineKind is not null
            || input.DeadlineAmount is not null;
        if (inputDueProvided && inputDeadlineProvided)
        {
            throw new OperationsValidationException(
                "Provide dueAt, a service window, or business deadline fields, not more than one group.");
        }

        if (requestedKind is CommitmentDeadlineKinds.Fixed && input.DeadlineAmount is not null)
        {
            throw new OperationsValidationException(
                "deadlineAmount requires deadlineKind business_days or business_hours.");
        }

        if (requestedKind is CommitmentDeadlineKinds.BusinessDays or CommitmentDeadlineKinds.BusinessHours)
        {
            RequireDeadlineAmount(input.DeadlineAmount, requestedKind);
        }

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

            var cleanCalendarId = input.CalendarId is null
                ? current.CalendarId
                : OptionalIdentifier(input.CalendarId, "calendarId");
            var calendar = cleanCalendarId is null
                ? null
                : LoadCalendarRow(connection, transaction, organizationId, cleanCalendarId)
                    ?? throw new OperationsValidationException(
                        "calendarId was not found in the organization.");
            var zone = input.TimeZone is not null
                ? RequireIanaTimeZone(input.TimeZone)
                : input.CalendarId is not null && calendar is not null
                    ? calendar.TimeZone
                    : current.TimeZone;
            if (calendar is not null
                && !string.Equals(zone, calendar.TimeZone, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "timeZone must match the governing calendar timeZone when calendarId is supplied.");
            }

            var cleanDue = current.DueAt;
            var cleanStart = current.ServiceWindowStart;
            var cleanEnd = current.ServiceWindowEnd;
            var cleanKind = current.DeadlineKind;
            var cleanAmount = current.DeadlineAmount;
            var cleanAnchor = current.DeadlineAnchorAt;
            if (inputDueProvided)
            {
                (cleanDue, cleanStart, cleanEnd) = NormalizeCommitmentDue(
                    input.DueAt,
                    input.ServiceWindowStart,
                    input.ServiceWindowEnd);
                cleanKind = CommitmentDeadlineKinds.Fixed;
                cleanAmount = null;
                cleanAnchor = null;
                if (calendar is not null
                    && cleanStart is not null
                    && cleanEnd is not null
                    && !OperationsCalendarResolver.IsWindowWithinOpenHours(
                        calendar, cleanStart.Value, cleanEnd.Value))
                {
                    throw new OperationsValidationException(
                        "serviceWindowStart and serviceWindowEnd must fall inside one open window of the governing calendar.");
                }
            }
            else if (inputDeadlineProvided || input.CalendarId is not null)
            {
                cleanKind = requestedKind ?? current.DeadlineKind;
                if (cleanKind == CommitmentDeadlineKinds.Fixed)
                {
                    if (current.DeadlineKind is CommitmentDeadlineKinds.BusinessDays
                        or CommitmentDeadlineKinds.BusinessHours
                        && input.DeadlineKind is null)
                    {
                        throw new OperationsValidationException(
                            "Provide dueAt or a service window when changing a business deadline to fixed.");
                    }

                    cleanAmount = null;
                    cleanAnchor = null;
                }
                else
                {
                    if (calendar is null)
                    {
                        throw new OperationsValidationException(
                            "calendarId is required when deadlineKind is business_days or business_hours.");
                    }

                    cleanAmount = input.DeadlineAmount ?? current.DeadlineAmount;
                    RequireDeadlineAmount(cleanAmount, cleanKind);
                    cleanAnchor = input.CalendarId is not null && input.DeadlineKind is null
                        && input.DeadlineAmount is null
                        ? current.DeadlineAnchorAt ?? now.ToUniversalTime()
                        : now.ToUniversalTime();
                    cleanStart = null;
                    cleanEnd = null;
                    cleanDue = ComputeBusinessDeadline(
                        calendar,
                        cleanAnchor.Value,
                        cleanKind,
                        cleanAmount!.Value);
                }
            }
            else if (calendar is not null
                     && cleanStart is not null
                     && cleanEnd is not null
                     && !OperationsCalendarResolver.IsWindowWithinOpenHours(
                         calendar, cleanStart.Value, cleanEnd.Value))
            {
                throw new OperationsValidationException(
                    "serviceWindowStart and serviceWindowEnd must fall inside one open window of the governing calendar.");
            }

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

            if (!string.Equals(current.CalendarId, cleanCalendarId, StringComparison.Ordinal))
            {
                changedFields.Add("calendarId");
            }

            if (!string.Equals(current.DeadlineKind, cleanKind, StringComparison.Ordinal))
            {
                changedFields.Add("deadlineKind");
            }

            if (current.DeadlineAmount != cleanAmount)
            {
                changedFields.Add("deadlineAmount");
            }

            if (changedFields.Count == 0)
            {
                var unchanged = EnrichCommitment(connection, transaction, current);
                transaction.Commit();
                return new CommitmentChangeResult(unchanged, unchanged, string.Empty, false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE commitments
                    SET due_at = $due, service_window_start = $start,
                        service_window_end = $end, time_zone = $zone,
                        calendar_id = $calendar, deadline_kind = $deadlineKind,
                        deadline_amount = $deadlineAmount,
                        deadline_anchor_at = $deadlineAnchor,
                        updated_at = $updated
                    WHERE organization_id = $organization AND operation_id = $operation
                      AND commitment_id = $commitment;
                    """;
                Add(command, "$due", cleanDue is null ? null : Timestamp(cleanDue.Value));
                Add(command, "$start", cleanStart is null ? null : Timestamp(cleanStart.Value));
                Add(command, "$end", cleanEnd is null ? null : Timestamp(cleanEnd.Value));
                Add(command, "$zone", zone);
                Add(command, "$calendar", cleanCalendarId);
                Add(command, "$deadlineKind", cleanKind);
                Add(command, "$deadlineAmount", cleanAmount);
                Add(command, "$deadlineAnchor", cleanAnchor is null ? null : Timestamp(cleanAnchor.Value));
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
            var updated = current with
            {
                DueAt = cleanDue,
                ServiceWindowStart = cleanStart,
                ServiceWindowEnd = cleanEnd,
                TimeZone = zone,
                CalendarId = cleanCalendarId,
                DeadlineKind = cleanKind,
                DeadlineAmount = cleanAmount,
                DeadlineAnchorAt = cleanAnchor,
                UpdatedAt = now,
            };
            updated = EnrichCommitment(connection, transaction, updated);
            transaction.Commit();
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
            var updated = current with
            {
                State = CommitmentStates.Fulfilled,
                FulfilledAt = now,
                UpdatedAt = now,
            };
            updated = EnrichCommitment(connection, transaction, updated);
            transaction.Commit();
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
            var updated = current with
            {
                State = CommitmentStates.Cancelled,
                CancelledAt = now,
                CancellationReasonCode = reason,
                UpdatedAt = now,
            };
            updated = EnrichCommitment(connection, transaction, updated);
            transaction.Commit();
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

    private static string RequireTimeZone(string? value) => RequireIanaTimeZone(value);

    private static string RequireIanaTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OperationsTimeZones.Default;
        }

        return OperationsTimeZones.RequireIana(value);
    }

    private static string NormalizeDeadlineKind(string value)
    {
        var kind = value.Trim().ToLowerInvariant();
        if (!CommitmentDeadlineKinds.IsValid(kind))
        {
            throw new OperationsValidationException(
                "deadlineKind must be fixed, business_days or business_hours.");
        }

        return kind;
    }

    private static void RequireDeadlineAmount(int? amount, string kind)
    {
        if (amount is null)
        {
            throw new OperationsValidationException(
                "deadlineAmount is required when deadlineKind is business_days or business_hours.");
        }

        if (kind == CommitmentDeadlineKinds.BusinessDays)
        {
            if (amount < 1 || amount > OperationsCalendarResolver.HorizonDays)
            {
                throw new OperationsValidationException(
                    $"deadlineAmount for business_days must be between 1 and {OperationsCalendarResolver.HorizonDays}.");
            }

            return;
        }

        if (amount < 1 || amount > OperationsCalendarResolver.HorizonDays * 24)
        {
            throw new OperationsValidationException(
                $"deadlineAmount for business_hours must be between 1 and {OperationsCalendarResolver.HorizonDays * 24}.");
        }
    }

    private static DateTimeOffset ComputeBusinessDeadline(
        OperationsCalendarRecord calendar,
        DateTimeOffset anchor,
        string kind,
        int amount) =>
        kind == CommitmentDeadlineKinds.BusinessDays
            ? OperationsCalendarResolver.AddBusinessDays(calendar, anchor, amount)
            : OperationsCalendarResolver.AddBusinessHours(calendar, anchor, amount);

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

    private static CommitmentRecord ReadCommitment(SqliteDataReader reader)
    {
        var dueAt = reader.IsDBNull(5) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(5));
        var kind = reader.GetString(17);
        return new CommitmentRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            dueAt,
            reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6)),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : ParseTimestamp(reader.GetString(13)),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            kind,
            reader.IsDBNull(18) ? null : reader.GetInt32(18),
            reader.IsDBNull(19) ? null : ParseTimestamp(reader.GetString(19)),
            kind == CommitmentDeadlineKinds.Fixed ? dueAt : null,
            null);
    }
}
