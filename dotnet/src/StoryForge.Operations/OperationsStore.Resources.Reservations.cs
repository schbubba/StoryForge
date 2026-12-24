using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public ReservationSetRecord HoldReservationSet(
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var result = HoldReservationSetInTransaction(
                connection, transaction, organizationId, input, actor, now);
            transaction.Commit();
            return result;
        }
    }

    public ReservationSetRecord? GetReservationSet(string organizationId, string reservationSetId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        lock (_gate)
        {
            using var connection = Open();
            return LoadReservationSet(connection, null, organizationId, reservationSetId);
        }
    }

    public IReadOnlyList<ReservationSetRecord> ListReservationSets(
        string organizationId,
        string? resourceId = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? status = null,
        DateTimeOffset? asOf = null,
        int limit = 200)
    {
        RequireOrganization(organizationId);
        _ = asOf;
        if (limit < 1 || limit > 200)
        {
            throw new OperationsValidationException("limit must be between 1 and 200.");
        }

        var cleanResource = NormalizeOptionalId(resourceId, "resourceId");
        var cleanStatus = string.IsNullOrWhiteSpace(status)
            ? null
            : RequireReservationStatus(status);
        var fromUtc = from?.ToUniversalTime();
        var toUtc = to?.ToUniversalTime();
        var asOfUtc = asOf?.ToUniversalTime();
        if (fromUtc is not null && toUtc is not null && toUtc <= fromUtc)
        {
            throw new OperationsValidationException("to must be later than from.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.reservation_set_id
                FROM reservation_sets AS s
                LEFT JOIN reservations AS r
                  ON r.organization_id = s.organization_id
                 AND r.reservation_set_id = s.reservation_set_id
                WHERE s.organization_id = $organization
                  AND ($status IS NULL OR s.status = $status)
                  AND ($resource IS NULL OR r.resource_id = $resource)
                  AND ($from IS NULL OR (r.end_at IS NOT NULL AND r.end_at > $from))
                  AND ($to IS NULL OR (r.start_at IS NOT NULL AND r.start_at < $to))
                  AND ($asOf IS NULL OR s.status <> 'held'
                       OR s.hold_expires_at IS NULL OR s.hold_expires_at > $asOf)
                GROUP BY s.reservation_set_id
                ORDER BY s.updated_at DESC, s.reservation_set_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", cleanStatus);
            Add(command, "$resource", cleanResource);
            Add(command, "$from", fromUtc is null ? null : Timestamp(fromUtc.Value));
            Add(command, "$to", toUtc is null ? null : Timestamp(toUtc.Value));
            Add(command, "$asOf", asOfUtc is null ? null : Timestamp(asOfUtc.Value));
            Add(command, "$limit", limit);
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }

            var result = new List<ReservationSetRecord>();
            foreach (var id in ids)
            {
                var set = LoadReservationSet(connection, null, organizationId, id);
                if (set is not null)
                {
                    result.Add(set);
                }
            }

            return result;
        }
    }

    public ReservationSetChangeResult? ConfirmReservationSet(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "confirm",
            null,
            null,
            null,
            null);

    public ReservationSetChangeResult? MoveReservationSet(
        string organizationId,
        string reservationSetId,
        DateTimeOffset? startAt,
        DateTimeOffset? endAt,
        int? holdMinutes,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "move",
            startAt,
            endAt,
            holdMinutes,
            null);

    public ReservationSetChangeResult? CancelReservationSet(
        string organizationId,
        string reservationSetId,
        string? reasonCode,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "cancel",
            null,
            null,
            null,
            reasonCode);

    public ReservationSetChangeResult? FulfillReservationSet(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "fulfill",
            null,
            null,
            null,
            null);

    public ReservationSetChangeResult? MarkReservationSetNoShow(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "no_show",
            null,
            null,
            null,
            null);

    public int ExpireReservationHolds(string organizationId, DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var expired = ExpireReservationHoldsInTransaction(
                connection, transaction, organizationId, nowUtc);
            transaction.Commit();
            return expired;
        }
    }

    public int ExpireReservationHolds(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organizations = new List<string>();
            using (var lookup = connection.CreateCommand())
            {
                lookup.Transaction = transaction;
                lookup.CommandText = """
                    SELECT DISTINCT organization_id
                    FROM reservation_sets
                    WHERE status = 'held'
                      AND hold_expires_at IS NOT NULL
                      AND hold_expires_at <= $now;
                    """;
                Add(lookup, "$now", Timestamp(nowUtc));
                using var reader = lookup.ExecuteReader();
                while (reader.Read())
                {
                    organizations.Add(reader.GetString(0));
                }
            }

            var expired = 0;
            foreach (var org in organizations)
            {
                expired += ExpireReservationHoldsInTransaction(
                    connection, transaction, org, nowUtc);
            }

            transaction.Commit();
            return expired;
        }
    }

    public void RemoveReservationSetForRollback(string organizationId, string reservationSetId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reservationSetId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveReservationSetRows(
                connection, transaction, organizationId, reservationSetId);
            transaction.Commit();
        }
    }

    public void RestoreReservationSet(string organizationId, ReservationSetRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveReservationSetRows(
                connection, transaction, organizationId, previous.ReservationSetId);
            var restored = previous with { OrganizationId = organizationId };
            InsertReservationSetRow(connection, transaction, restored);
            foreach (var item in restored.Items)
            {
                InsertReservationRow(connection, transaction, item with
                {
                    OrganizationId = organizationId,
                    ReservationSetId = restored.ReservationSetId,
                });
            }

            transaction.Commit();
        }
    }

    private static int ExpireReservationHoldsInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        DateTimeOffset nowUtc)
    {
        var expiredIds = new List<string>();
        using (var lookup = connection.CreateCommand())
        {
            lookup.Transaction = transaction;
            lookup.CommandText = """
                SELECT reservation_set_id
                FROM reservation_sets
                WHERE organization_id = $organization
                  AND status = 'held'
                  AND hold_expires_at IS NOT NULL
                  AND hold_expires_at <= $now
                ORDER BY updated_at, reservation_set_id;
                """;
            Add(lookup, "$organization", organizationId);
            Add(lookup, "$now", Timestamp(nowUtc));
            using var reader = lookup.ExecuteReader();
            while (reader.Read())
            {
                expiredIds.Add(reader.GetString(0));
            }
        }

        var expired = 0;
        foreach (var setId in expiredIds)
        {
            var current = LoadReservationSet(connection, transaction, organizationId, setId);
            if (current is null || current.Status != OperationsReservationStatuses.Held)
            {
                continue;
            }

            var newVersion = current.Version + 1;
            using (var updateSet = connection.CreateCommand())
            {
                updateSet.Transaction = transaction;
                updateSet.CommandText = """
                    UPDATE reservation_sets
                    SET status = 'expired', version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND reservation_set_id = $set;
                    """;
                Add(updateSet, "$version", newVersion);
                Add(updateSet, "$updated", Timestamp(nowUtc));
                Add(updateSet, "$organization", organizationId);
                Add(updateSet, "$set", setId);
                updateSet.ExecuteNonQuery();
            }

            using (var updateItems = connection.CreateCommand())
            {
                updateItems.Transaction = transaction;
                updateItems.CommandText = """
                    UPDATE reservations
                    SET status = 'expired', version = version + 1, updated_at = $updated
                    WHERE organization_id = $organization AND reservation_set_id = $set;
                    """;
                Add(updateItems, "$updated", Timestamp(nowUtc));
                Add(updateItems, "$organization", organizationId);
                Add(updateItems, "$set", setId);
                updateItems.ExecuteNonQuery();
            }

            var updated = current with
            {
                Status = OperationsReservationStatuses.Expired,
                Version = newVersion,
                UpdatedAt = nowUtc,
                Items = current.Items.Select(item => item with
                {
                    Status = OperationsReservationStatuses.Expired,
                    Version = item.Version + 1,
                    UpdatedAt = nowUtc,
                }).ToArray(),
            };
            WriteReservationEvent(
                connection,
                transaction,
                updated,
                OperationsReservationStatuses.Held,
                "reservation.changed",
                "expired",
                null,
                new OperationsActor("system", null),
                nowUtc);
            expired++;
        }

        return expired;
    }

    private static void PersistReservationUpdate(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationSetRecord updated)
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE reservation_sets
                SET status = $status, version = $version,
                    hold_expires_at = $hold, updated_at = $updated,
                    cancelled_at = $cancelled, fulfilled_at = $fulfilled,
                    no_show_at = $noShow
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(command, "$status", updated.Status);
            Add(command, "$version", updated.Version);
            Add(command, "$hold", updated.HoldExpiresAt is null
                ? null : Timestamp(updated.HoldExpiresAt.Value));
            Add(command, "$updated", Timestamp(updated.UpdatedAt));
            Add(command, "$cancelled", updated.CancelledAt is null
                ? null : Timestamp(updated.CancelledAt.Value));
            Add(command, "$fulfilled", updated.FulfilledAt is null
                ? null : Timestamp(updated.FulfilledAt.Value));
            Add(command, "$noShow", updated.NoShowAt is null
                ? null : Timestamp(updated.NoShowAt.Value));
            Add(command, "$organization", updated.OrganizationId);
            Add(command, "$set", updated.ReservationSetId);
            command.ExecuteNonQuery();
        }

        using (var items = connection.CreateCommand())
        {
            items.Transaction = transaction;
            items.CommandText = """
                UPDATE reservations
                SET status = $status, version = $version,
                    start_at = $start, end_at = $end,
                    blocked_start_at = $blockedStart, blocked_end_at = $blockedEnd,
                    hold_expires_at = $hold, setup_buffer_seconds = $setup,
                    teardown_buffer_seconds = $teardown, min_gap_seconds = $gap,
                    updated_at = $updated
                WHERE organization_id = $organization AND reservation_set_id = $set
                  AND reservation_id = $reservation;
                """;
            foreach (var item in updated.Items)
            {
                items.Parameters.Clear();
                Add(items, "$status", item.Status);
                Add(items, "$version", item.Version);
                Add(items, "$start", Timestamp(item.StartAt));
                Add(items, "$end", Timestamp(item.EndAt));
                Add(items, "$blockedStart", Timestamp(item.BlockedStartAt));
                Add(items, "$blockedEnd", Timestamp(item.BlockedEndAt));
                Add(items, "$hold", item.HoldExpiresAt is null
                    ? null : Timestamp(item.HoldExpiresAt.Value));
                Add(items, "$setup", item.SetupBufferSeconds);
                Add(items, "$teardown", item.TeardownBufferSeconds);
                Add(items, "$gap", item.MinGapSeconds);
                Add(items, "$updated", Timestamp(item.UpdatedAt));
                Add(items, "$organization", updated.OrganizationId);
                Add(items, "$set", updated.ReservationSetId);
                Add(items, "$reservation", item.ReservationId);
                items.ExecuteNonQuery();
            }
        }
    }

    private static void WriteReservationEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationSetRecord set,
        string? priorStatus,
        string eventType,
        string changeType,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["reservationSetId"] = set.ReservationSetId,
            ["reservationIds"] = set.Items.Select(item => item.ReservationId).ToArray(),
            ["resourceIds"] = set.Items.Select(item => item.ResourceId).ToArray(),
            ["status"] = set.Status,
            ["changeType"] = changeType,
            ["version"] = set.Version,
            ["startAt"] = Timestamp(set.Items[0].StartAt),
            ["endAt"] = Timestamp(set.Items[0].EndAt),
        };
        if (priorStatus is not null)
        {
            metadata["priorStatus"] = priorStatus;
        }

        if (set.Items.Count == 1)
        {
            metadata["quantity"] = set.Items[0].Quantity;
        }

        if (set.HoldExpiresAt is not null)
        {
            metadata["holdExpiresAt"] = Timestamp(set.HoldExpiresAt.Value);
        }

        if (set.OperationId is not null)
        {
            metadata["operationId"] = set.OperationId;
        }

        if (set.CommitmentId is not null)
        {
            metadata["commitmentId"] = set.CommitmentId;
        }

        if (set.WorkItemId is not null)
        {
            metadata["workItemId"] = set.WorkItemId;
        }

        if (reasonCode is not null)
        {
            metadata["reasonCode"] = reasonCode;
        }

        var eventKey = eventType == "reservation.created"
            ? $"reservation.created:{set.ReservationSetId}"
            : $"{eventType}:{set.ReservationSetId}:{set.Version}";
        InsertTimeline(
            connection,
            transaction,
            set.OrganizationId,
            set.OperationId,
            "reservation",
            set.ReservationSetId,
            eventType,
            actor,
            eventType,
            metadata,
            now,
            businessEventKey: eventKey,
            businessSubjectType: "reservation",
            businessSubjectId: set.ReservationSetId,
            businessPayload: metadata);
    }

    private static ReservationRecord ReadReservation(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetInt32(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.GetString(13),
            reader.GetInt32(14),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            reader.GetInt32(16),
            reader.GetInt32(17),
            reader.GetInt32(18),
            ParseTimestamp(reader.GetString(19)),
            ParseTimestamp(reader.GetString(20)));

    private static ReservationSetRecord? LoadReservationSet(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string reservationSetId)
    {
        ReservationSetRecord? set = null;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT {ReservationSetColumns}
                FROM reservation_sets
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$set", reservationSetId);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                set = new ReservationSetRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
                    ParseTimestamp(reader.GetString(8)),
                    ParseTimestamp(reader.GetString(9)),
                    reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
                    reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
                    reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)),
                    []);
            }
        }

        if (set is null)
        {
            return null;
        }

        using (var items = connection.CreateCommand())
        {
            items.Transaction = transaction;
            items.CommandText = $"""
                SELECT {ReservationColumns}
                FROM reservations
                WHERE organization_id = $organization AND reservation_set_id = $set
                ORDER BY resource_id, reservation_id;
                """;
            Add(items, "$organization", organizationId);
            Add(items, "$set", reservationSetId);
            using var reader = items.ExecuteReader();
            var rows = new List<ReservationRecord>();
            while (reader.Read())
            {
                rows.Add(ReadReservation(reader));
            }

            return set with { Items = rows };
        }
    }

    private static void InsertReservationSetRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationSetRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO reservation_sets (
                reservation_set_id, organization_id, status, version,
                operation_id, commitment_id, work_item_id, hold_expires_at,
                created_at, updated_at, cancelled_at, fulfilled_at, no_show_at)
            VALUES (
                $id, $organization, $status, $version,
                $operation, $commitment, $workItem, $hold,
                $created, $updated, $cancelled, $fulfilled, $noShow);
            """;
        Add(command, "$id", record.ReservationSetId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$status", record.Status);
        Add(command, "$version", record.Version);
        Add(command, "$operation", record.OperationId);
        Add(command, "$commitment", record.CommitmentId);
        Add(command, "$workItem", record.WorkItemId);
        Add(command, "$hold", record.HoldExpiresAt is null
            ? null : Timestamp(record.HoldExpiresAt.Value));
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$cancelled", record.CancelledAt is null
            ? null : Timestamp(record.CancelledAt.Value));
        Add(command, "$fulfilled", record.FulfilledAt is null
            ? null : Timestamp(record.FulfilledAt.Value));
        Add(command, "$noShow", record.NoShowAt is null
            ? null : Timestamp(record.NoShowAt.Value));
        command.ExecuteNonQuery();
    }

    private static void InsertReservationRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO reservations (
                reservation_id, organization_id, reservation_set_id,
                resource_id, resource_type_id, operation_id, commitment_id,
                work_item_id, quantity, start_at, end_at, blocked_start_at,
                blocked_end_at, status, version, hold_expires_at,
                setup_buffer_seconds, teardown_buffer_seconds,
                min_gap_seconds, created_at, updated_at)
            VALUES (
                $id, $organization, $set,
                $resource, $type, $operation, $commitment,
                $workItem, $quantity, $start, $end, $blockedStart,
                $blockedEnd, $status, $version, $hold,
                $setup, $teardown,
                $gap, $created, $updated);
            """;
        Add(command, "$id", record.ReservationId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$set", record.ReservationSetId);
        Add(command, "$resource", record.ResourceId);
        Add(command, "$type", record.ResourceTypeId);
        Add(command, "$operation", record.OperationId);
        Add(command, "$commitment", record.CommitmentId);
        Add(command, "$workItem", record.WorkItemId);
        Add(command, "$quantity", record.Quantity);
        Add(command, "$start", Timestamp(record.StartAt));
        Add(command, "$end", Timestamp(record.EndAt));
        Add(command, "$blockedStart", Timestamp(record.BlockedStartAt));
        Add(command, "$blockedEnd", Timestamp(record.BlockedEndAt));
        Add(command, "$status", record.Status);
        Add(command, "$version", record.Version);
        Add(command, "$hold", record.HoldExpiresAt is null
            ? null : Timestamp(record.HoldExpiresAt.Value));
        Add(command, "$setup", record.SetupBufferSeconds);
        Add(command, "$teardown", record.TeardownBufferSeconds);
        Add(command, "$gap", record.MinGapSeconds);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static void RemoveReservationSetRows(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string reservationSetId)
    {
        using (var items = connection.CreateCommand())
        {
            items.Transaction = transaction;
            items.CommandText = """
                DELETE FROM reservations
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(items, "$organization", organizationId);
            Add(items, "$set", reservationSetId);
            items.ExecuteNonQuery();
        }

        using (var set = connection.CreateCommand())
        {
            set.Transaction = transaction;
            set.CommandText = """
                DELETE FROM reservation_sets
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(set, "$organization", organizationId);
            Add(set, "$set", reservationSetId);
            set.ExecuteNonQuery();
        }
    }

    private sealed record PreparedReservation(
        ResourceRecord Resource,
        int Quantity,
        DateTimeOffset StartAt,
        DateTimeOffset EndAt,
        DateTimeOffset BlockedStartAt,
        DateTimeOffset BlockedEndAt);
}
