using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    internal static ReservationSetRecord HoldReservationSetInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var nowUtc = now.ToUniversalTime();
        ExpireReservationHoldsInTransaction(connection, transaction, organizationId, nowUtc);
        var items = input.Items ?? [];
        if (items.Count == 0 || items.Count > MaxReservationItems)
        {
            throw new OperationsValidationException(
                $"A reservation set must contain between 1 and {MaxReservationItems} items.");
        }

        var operationId = NormalizeOptionalId(input.OperationId, "operationId");
        var commitmentId = NormalizeOptionalId(input.CommitmentId, "commitmentId");
        var workItemId = NormalizeOptionalId(input.WorkItemId, "workItemId");
        if (operationId is not null
            && !RowExists(
                connection, transaction,
                "SELECT 1 FROM operations WHERE organization_id = $organization AND operation_id = $id",
                organizationId, operationId))
        {
            throw new OperationsNotFoundException("operation", operationId);
        }

        if (commitmentId is not null
            && !RowExists(
                connection, transaction,
                "SELECT 1 FROM commitments WHERE organization_id = $organization AND commitment_id = $id",
                organizationId, commitmentId))
        {
            throw new OperationsNotFoundException("commitment", commitmentId);
        }

        if (workItemId is not null
            && !RowExists(
                connection, transaction,
                "SELECT 1 FROM work_items WHERE organization_id = $organization AND work_item_id = $id",
                organizationId, workItemId))
        {
            throw new OperationsNotFoundException("work_item", workItemId);
        }

        var holdMinutes = input.HoldMinutes ?? 15;
        if (holdMinutes < 1 || holdMinutes > MaxReservationHoldMinutes)
        {
            throw new OperationsValidationException(
                $"holdMinutes must be between 1 and {MaxReservationHoldMinutes}.");
        }

        var seenResources = new HashSet<string>(StringComparer.Ordinal);
        var prepared = new List<PreparedReservation>();
        foreach (var item in items)
        {
            if (item is null)
            {
                throw new OperationsValidationException("Reservation items cannot be null.");
            }

            var resourceId = NormalizeOptionalId(item.ResourceId, "resourceId")
                ?? throw new OperationsValidationException("resourceId is required.");
            if (!seenResources.Add(resourceId))
            {
                throw new OperationsValidationException(
                    "A reservation set cannot contain the same resource twice.");
            }

            if (item.StartAt is null || item.EndAt is null)
            {
                throw new OperationsValidationException(
                    "startAt and endAt are required for every reservation item.");
            }

            var start = item.StartAt.Value.ToUniversalTime();
            var end = item.EndAt.Value.ToUniversalTime();
            ValidateReservationInterval(start, end);
            var resource = LoadResourceRow(connection, transaction, organizationId, resourceId)
                ?? throw new OperationsNotFoundException("resource", resourceId);
            if (resource.Status != OperationsResourceStatuses.Active)
            {
                throw new OperationsValidationException(
                    $"Resource '{resourceId}' is disabled and cannot be reserved.");
            }

            var quantity = item.Quantity ?? 1;
            if (quantity < 1 || quantity > resource.Capacity)
            {
                throw new OperationsValidationException(
                    $"quantity must be between 1 and the capacity of resource '{resourceId}'.");
            }

            var calendar = resource.CalendarId is null
                ? null
                : LoadCalendarRow(connection, transaction, organizationId, resource.CalendarId);
            if (resource.CalendarId is not null && calendar is null)
            {
                throw new OperationsValidationException(
                    $"The calendar for resource '{resourceId}' was not found.");
            }

            var blockedStart = start.AddSeconds(-resource.SetupBufferSeconds);
            var blockedEnd = end.AddSeconds(resource.TeardownBufferSeconds);
            if (!IsBlockedIntervalOpen(
                    connection, transaction, resource, calendar, blockedStart, blockedEnd))
            {
                throw new OperationsReservationConflictException(resourceId, []);
            }

            FindCompetingReservations(
                connection,
                transaction,
                organizationId,
                resource,
                blockedStart,
                blockedEnd,
                quantity,
                resource.MinGapSeconds,
                nowUtc,
                excludeSetId: null);
            prepared.Add(new PreparedReservation(
                resource,
                quantity,
                start,
                end,
                blockedStart,
                blockedEnd));
        }

        var setId = OperationsIds.NewReservationSet();
        var holdExpiresAt = nowUtc.AddMinutes(holdMinutes);
        var records = new List<ReservationRecord>();
        foreach (var item in prepared)
        {
            records.Add(new ReservationRecord(
                OperationsIds.NewReservation(),
                organizationId,
                setId,
                item.Resource.ResourceId,
                item.Resource.ResourceTypeId,
                operationId,
                commitmentId,
                workItemId,
                item.Quantity,
                item.StartAt,
                item.EndAt,
                item.BlockedStartAt,
                item.BlockedEndAt,
                OperationsReservationStatuses.Held,
                1,
                holdExpiresAt,
                item.Resource.SetupBufferSeconds,
                item.Resource.TeardownBufferSeconds,
                item.Resource.MinGapSeconds,
                nowUtc,
                nowUtc));
        }

        var set = new ReservationSetRecord(
            setId,
            organizationId,
            OperationsReservationStatuses.Held,
            1,
            operationId,
            commitmentId,
            workItemId,
            holdExpiresAt,
            nowUtc,
            nowUtc,
            null,
            null,
            null,
            records);
        InsertReservationSetRow(connection, transaction, set);
        foreach (var record in records)
        {
            InsertReservationRow(connection, transaction, record);
        }

        WriteReservationEvent(
            connection,
            transaction,
            set,
            OperationsReservationStatuses.Held,
            "reservation.created",
            "held",
            null,
            actor,
            nowUtc);
        return set;
    }

    private ReservationSetChangeResult? RunReservationCommand(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now,
        string command,
        DateTimeOffset? startAt,
        DateTimeOffset? endAt,
        int? holdMinutes,
        string? reasonCode)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        ArgumentNullException.ThrowIfNull(actor);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            ExpireReservationHoldsInTransaction(connection, transaction, organizationId, nowUtc);
            var current = LoadReservationSet(
                connection, transaction, organizationId, reservationSetId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (expectedVersion is not null && current.Version != expectedVersion.Value)
            {
                throw new OperationsPreconditionFailedException(
                    "The reservation changed since it was read. Reload and try again.");
            }

            ReservationSetRecord updated;
            var changed = new List<string>();
            string eventType;
            string changeType;
            var newHoldExpires = current.HoldExpiresAt;
            DateTimeOffset? cancelledAt = current.CancelledAt;
            DateTimeOffset? fulfilledAt = current.FulfilledAt;
            DateTimeOffset? noShowAt = current.NoShowAt;
            var newStatus = current.Status;
            switch (command)
            {
                case "confirm":
                    if (current.Status != OperationsReservationStatuses.Held)
                    {
                        throw new OperationsConflictException(
                            "Only held reservations can be confirmed.",
                            "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.Confirmed;
                    newHoldExpires = null;
                    changed.Add("status");
                    changed.Add("holdExpiresAt");
                    eventType = "reservation.changed";
                    changeType = "confirmed";
                    break;
                case "move":
                {
                    if (current.Status is not (OperationsReservationStatuses.Held
                        or OperationsReservationStatuses.Confirmed))
                    {
                        throw new OperationsConflictException(
                            "Only held or confirmed reservations can be moved.",
                            "reservation.state");
                    }

                    if (startAt is null || endAt is null)
                    {
                        throw new OperationsValidationException(
                            "startAt and endAt are required to move a reservation.");
                    }

                    var newStart = startAt.Value.ToUniversalTime();
                    var newEnd = endAt.Value.ToUniversalTime();
                    ValidateReservationInterval(newStart, newEnd);
                    if (current.Status == OperationsReservationStatuses.Confirmed
                        && holdMinutes is not null)
                    {
                        throw new OperationsValidationException(
                            "holdMinutes is only allowed for held reservations.");
                    }

                    if (current.Status == OperationsReservationStatuses.Held
                        && holdMinutes is not null)
                    {
                        RequireHoldMinutes(holdMinutes.Value);
                        newHoldExpires = nowUtc.AddMinutes(holdMinutes.Value);
                    }

                    var movedItems = new List<ReservationRecord>();
                    foreach (var item in current.Items)
                    {
                        var resource = LoadResourceRow(
                                connection, transaction, organizationId, item.ResourceId)
                            ?? throw new OperationsNotFoundException("resource", item.ResourceId);
                        if (resource.Status != OperationsResourceStatuses.Active)
                        {
                            throw new OperationsValidationException(
                                $"Resource '{resource.ResourceId}' is disabled and cannot be reserved.");
                        }

                        var calendar = resource.CalendarId is null
                            ? null
                            : LoadCalendarRow(
                                connection, transaction, organizationId, resource.CalendarId);
                        if (resource.CalendarId is not null && calendar is null)
                        {
                            throw new OperationsValidationException(
                                $"The calendar for resource '{resource.ResourceId}' was not found.");
                        }

                        var blockedStart = newStart.AddSeconds(-resource.SetupBufferSeconds);
                        var blockedEnd = newEnd.AddSeconds(resource.TeardownBufferSeconds);
                        if (!IsBlockedIntervalOpen(
                                connection, transaction, resource, calendar,
                                blockedStart, blockedEnd))
                        {
                            throw new OperationsReservationConflictException(
                                resource.ResourceId, []);
                        }

                        FindCompetingReservations(
                            connection,
                            transaction,
                            organizationId,
                            resource,
                            blockedStart,
                            blockedEnd,
                            item.Quantity,
                            resource.MinGapSeconds,
                            nowUtc,
                            reservationSetId);
                        movedItems.Add(item with
                        {
                            StartAt = newStart,
                            EndAt = newEnd,
                            BlockedStartAt = blockedStart,
                            BlockedEndAt = blockedEnd,
                            SetupBufferSeconds = resource.SetupBufferSeconds,
                            TeardownBufferSeconds = resource.TeardownBufferSeconds,
                            MinGapSeconds = resource.MinGapSeconds,
                        });
                    }

                    var anyMoveChange = movedItems.Any(newItem =>
                    {
                        var old = current.Items.First(item =>
                            string.Equals(
                                item.ReservationId, newItem.ReservationId,
                                StringComparison.Ordinal));
                        return old.StartAt != newItem.StartAt || old.EndAt != newItem.EndAt;
                    }) || current.HoldExpiresAt != newHoldExpires;
                    if (!anyMoveChange)
                    {
                        transaction.Commit();
                        return new ReservationSetChangeResult(current, current, [], false);
                    }

                    var version = current.Version + 1;
                    updated = current with
                    {
                        Version = version,
                        HoldExpiresAt = newHoldExpires,
                        UpdatedAt = nowUtc,
                        Items = movedItems.Select(item => item with
                        {
                            Version = version,
                            HoldExpiresAt = newHoldExpires,
                            UpdatedAt = nowUtc,
                        }).ToArray(),
                    };
                    if (current.Items.Any(item => item.StartAt != updated.Items[0].StartAt))
                    {
                        changed.Add("startAt");
                        changed.Add("endAt");
                    }
                    else
                    {
                        changed.Add("startAt");
                        changed.Add("endAt");
                    }

                    if (current.HoldExpiresAt != newHoldExpires)
                    {
                        changed.Add("holdExpiresAt");
                    }

                    PersistReservationUpdate(connection, transaction, updated);
                    WriteReservationEvent(
                        connection, transaction, updated, current.Status,
                        "reservation.changed", "moved", null, actor, nowUtc);
                    transaction.Commit();
                    return new ReservationSetChangeResult(current, updated, changed, true);
                }
                case "cancel":
                {
                    if (current.Status is not (OperationsReservationStatuses.Held
                        or OperationsReservationStatuses.Confirmed))
                    {
                        throw new OperationsConflictException(
                            "Only held or confirmed reservations can be cancelled.",
                            "reservation.state");
                    }

                    var cleanReason = OperationsCalendarValidation.OptionalReasonCode(
                        reasonCode);
                    newStatus = OperationsReservationStatuses.Cancelled;
                    newHoldExpires = null;
                    cancelledAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.cancelled";
                    changeType = "cancelled";
                    var version = current.Version + 1;
                    updated = current with
                    {
                        Status = newStatus,
                        Version = version,
                        HoldExpiresAt = null,
                        UpdatedAt = nowUtc,
                        CancelledAt = cancelledAt,
                        Items = current.Items.Select(item => item with
                        {
                            Status = newStatus,
                            Version = version,
                            HoldExpiresAt = null,
                            UpdatedAt = nowUtc,
                        }).ToArray(),
                    };
                    PersistReservationUpdate(connection, transaction, updated);
                    WriteReservationEvent(
                        connection, transaction, updated, current.Status,
                        eventType, changeType, cleanReason, actor, nowUtc);
                    transaction.Commit();
                    return new ReservationSetChangeResult(current, updated, changed, true);
                }
                case "fulfill":
                    if (current.Status != OperationsReservationStatuses.Confirmed)
                    {
                        throw new OperationsConflictException(
                            "Only confirmed reservations can be fulfilled.",
                            "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.Fulfilled;
                    newHoldExpires = null;
                    fulfilledAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.changed";
                    changeType = "fulfilled";
                    break;
                case "no_show":
                    if (current.Status != OperationsReservationStatuses.Confirmed)
                    {
                        throw new OperationsConflictException(
                            "Only confirmed reservations can be marked no-show.",
                            "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.NoShow;
                    newHoldExpires = null;
                    noShowAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.changed";
                    changeType = "no_show";
                    break;
                default:
                    throw new OperationsValidationException("Unknown reservation command.");
            }

            var nextVersion = current.Version + 1;
            updated = current with
            {
                Status = newStatus,
                Version = nextVersion,
                HoldExpiresAt = newHoldExpires,
                UpdatedAt = nowUtc,
                CancelledAt = cancelledAt,
                FulfilledAt = fulfilledAt,
                NoShowAt = noShowAt,
                Items = current.Items.Select(item => item with
                {
                    Status = newStatus,
                    Version = nextVersion,
                    HoldExpiresAt = newHoldExpires,
                    UpdatedAt = nowUtc,
                }).ToArray(),
            };
            PersistReservationUpdate(connection, transaction, updated);
            WriteReservationEvent(
                connection, transaction, updated, current.Status,
                eventType, changeType, null, actor, nowUtc);
            transaction.Commit();
            return new ReservationSetChangeResult(current, updated, changed, true);
        }
    }

    private static void FindCompetingReservations(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        ResourceRecord resource,
        DateTimeOffset candidateBlockedStart,
        DateTimeOffset candidateBlockedEnd,
        int candidateQuantity,
        int candidateMinGapSeconds,
        DateTimeOffset nowUtc,
        string? excludeSetId)
    {
        var candidateOccupiedStart = candidateBlockedStart.AddSeconds(-candidateMinGapSeconds);
        var candidateOccupiedEnd = candidateBlockedEnd.AddSeconds(candidateMinGapSeconds);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT r.reservation_id, r.quantity, r.blocked_start_at,
                   r.blocked_end_at, r.min_gap_seconds
            FROM reservations AS r
            JOIN reservation_sets AS s
              ON s.organization_id = r.organization_id
             AND s.reservation_set_id = r.reservation_set_id
            WHERE r.organization_id = $organization
              AND r.resource_id = $resource
              AND (r.status = 'confirmed'
                OR (r.status = 'held' AND r.hold_expires_at IS NOT NULL
                    AND r.hold_expires_at > $now))
              AND ($exclude IS NULL OR r.reservation_set_id <> $exclude)
              AND r.blocked_start_at < $upper
              AND r.blocked_end_at > $lower
            ORDER BY r.blocked_start_at, r.reservation_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$resource", resource.ResourceId);
        Add(command, "$now", Timestamp(nowUtc));
        Add(command, "$exclude", excludeSetId);
        Add(command, "$lower", Timestamp(candidateOccupiedStart.AddDays(-15)));
        Add(command, "$upper", Timestamp(candidateOccupiedEnd.AddDays(15)));
        using var reader = command.ExecuteReader();
        var competing = new List<string>();
        var total = 0;
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var quantity = reader.GetInt32(1);
            var blockedStart = ParseTimestamp(reader.GetString(2));
            var blockedEnd = ParseTimestamp(reader.GetString(3));
            var gap = reader.GetInt32(4);
            var occupiedStart = blockedStart.AddSeconds(-gap);
            var occupiedEnd = blockedEnd.AddSeconds(gap);
            if (occupiedStart < candidateOccupiedEnd
                && occupiedEnd > candidateOccupiedStart)
            {
                competing.Add(id);
                total += quantity;
            }
        }

        if (total + candidateQuantity > resource.Capacity)
        {
            throw new OperationsReservationConflictException(
                resource.ResourceId, competing.Take(100).ToArray());
        }
    }

    private static void ValidateReservationInterval(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            throw new OperationsValidationException("endAt must be later than startAt.");
        }

        if ((end - start).TotalDays > MaxReservationDurationDays)
        {
            throw new OperationsValidationException(
                $"A reservation must not exceed {MaxReservationDurationDays} days.");
        }
    }

    private static void RequireHoldMinutes(int holdMinutes)
    {
        if (holdMinutes < 1 || holdMinutes > MaxReservationHoldMinutes)
        {
            throw new OperationsValidationException(
                $"holdMinutes must be between 1 and {MaxReservationHoldMinutes}.");
        }
    }

    private static bool RowExists(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        string organizationId,
        string id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        Add(command, "$organization", organizationId);
        Add(command, "$id", id);
        return command.ExecuteScalar() is not null;
    }

    private static string RequireReservationStatus(string? value)
    {
        var text = value?.Trim();
        if (!OperationsReservationStatuses.IsValid(text))
        {
            throw new OperationsValidationException(
                "status must be held, confirmed, cancelled, fulfilled, no_show or expired.");
        }

        return text!;
    }
}
