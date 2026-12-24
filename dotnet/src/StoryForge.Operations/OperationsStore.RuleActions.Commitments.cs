using System.Text.Json;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionCommitment(
        RuleActionContext context,
        RuleActionState state)
    {
        var connection = context.Connection;
        var transaction = context.Transaction;
        var org = context.OrganizationId;
        var actor = context.Actor;
        var action = context.Action;
        var fields = context.Fields;
        var target = context.Target;
        var now = context.Now;

        switch (action.Kind)
        {
            case "commitment.create":
            {
                var operationId = RequiredString(target, "operationId");
                if (ReadOperationRow(connection, transaction, org, operationId) is null)
                {
                    throw new OperationsValidationException("target.missing");
                }

                var kind = PlannedString(fields, "kind")?.Trim() ?? string.Empty;
                if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
                {
                    throw new OperationsValidationException("kind is required.");
                }

                var dueAt = PlannedTimestamp(fields, "dueAt")
                    ?? throw new OperationsValidationException("action.invalid-fields");
                var zone = RequireTimeZone(PlannedString(fields, "timeZone"));
                var party = OptionalIdentifier(
                    PlannedString(fields, "responsiblePartyId"), "responsiblePartyId");
                if (party is not null && !PartyExists(connection, transaction, org, party))
                {
                    throw new OperationsValidationException("responsiblePartyId was not found.");
                }

                var id = OperationsIds.NewCommitment();
                using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO commitments (
                            commitment_id, organization_id, operation_id, kind, title,
                            due_at, service_window_start, service_window_end, time_zone,
                            responsible_party_id, state, created_at, updated_at,
                            fulfilled_at, cancelled_at, cancellation_reason_code)
                        VALUES (
                            $id, $organization, $operation, $kind, 'Rule commitment',
                            $due, NULL, NULL, $zone,
                            $party, 'promised', $created, $updated,
                            NULL, NULL, NULL);
                        """;
                    Add(insert, "$id", id);
                    Add(insert, "$organization", org);
                    Add(insert, "$operation", operationId);
                    Add(insert, "$kind", kind);
                    Add(insert, "$due", Timestamp(dueAt));
                    Add(insert, "$zone", zone);
                    Add(insert, "$party", party);
                    Add(insert, "$created", Timestamp(now));
                    Add(insert, "$updated", Timestamp(now));
                    insert.ExecuteNonQuery();
                }

                InsertTimeline(
                    connection, transaction, org, operationId,
                    "commitment", id, "commitment.created", actor, "commitment.created",
                    new Dictionary<string, object?>
                    {
                        ["kind"] = kind,
                        ["state"] = CommitmentStates.Promised,
                    },
                    now);
                state.OperationId = operationId;
                state.TargetType = "commitment";
                state.TargetId = id;
                break;
            }
            case "commitment.change_due":
            case "commitment.fulfill":
            case "commitment.cancel":
            {
                var commitmentId = RequiredString(target, "commitmentId");
                string? ownerOperationId;
                using (var owner = connection.CreateCommand())
                {
                    owner.Transaction = transaction;
                    owner.CommandText = """
                        SELECT operation_id FROM commitments
                        WHERE organization_id = $organization AND commitment_id = $commitment;
                        """;
                    Add(owner, "$organization", org);
                    Add(owner, "$commitment", commitmentId);
                    ownerOperationId = owner.ExecuteScalar() as string;
                }

                var current = ownerOperationId is null
                    ? null
                    : ReadCommitmentRow(
                        connection, transaction, org, ownerOperationId, commitmentId);
                if (current is null)
                {
                    throw new OperationsValidationException("target.missing");
                }

                var operationId = current.OperationId;
                if (CommitmentStates.IsTerminal(current.State))
                {
                    throw new OperationsConflictException("terminal");
                }

                switch (action.Kind)
                {
                    case "commitment.change_due":
                    {
                        var dueAt = PlannedTimestamp(fields, "dueAt");
                        var (cleanDue, _, _) = NormalizeCommitmentDue(dueAt, null, null);
                        var zone = PlannedString(fields, "timeZone") is { } requestedZone
                            ? RequireTimeZone(requestedZone) : current.TimeZone;
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE commitments
                            SET due_at = $due, time_zone = $zone, updated_at = $updated
                            WHERE organization_id = $organization AND operation_id = $operation
                              AND commitment_id = $commitment;
                            """;
                        Add(update, "$due", cleanDue is null ? null : Timestamp(cleanDue.Value));
                        Add(update, "$zone", zone);
                        Add(update, "$updated", Timestamp(now));
                        Add(update, "$organization", org);
                        Add(update, "$operation", operationId);
                        Add(update, "$commitment", commitmentId);
                        update.ExecuteNonQuery();
                        InsertTimeline(
                            connection, transaction, org, operationId,
                            "commitment", commitmentId, "commitment.due_changed", actor,
                            "commitment.due_changed",
                            new Dictionary<string, object?>
                            {
                                ["changedFields"] = new[] { "dueAt" },
                            },
                            now);
                        break;
                    }
                    case "commitment.fulfill":
                    {
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE commitments
                            SET state = 'fulfilled', fulfilled_at = $updated, updated_at = $updated
                            WHERE organization_id = $organization AND operation_id = $operation
                              AND commitment_id = $commitment;
                            """;
                        Add(update, "$updated", Timestamp(now));
                        Add(update, "$organization", org);
                        Add(update, "$operation", operationId);
                        Add(update, "$commitment", commitmentId);
                        update.ExecuteNonQuery();
                        InsertTimeline(
                            connection, transaction, org, operationId,
                            "commitment", commitmentId, "commitment.fulfilled", actor,
                            "commitment.fulfilled",
                            new Dictionary<string, object?>
                            {
                                ["priorState"] = current.State,
                                ["state"] = CommitmentStates.Fulfilled,
                            },
                            now);
                        break;
                    }
                    default:
                    {
                        var reason = PlannedString(fields, "reasonCode");
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE commitments
                            SET state = 'cancelled', cancelled_at = $updated,
                                cancellation_reason_code = $reason, updated_at = $updated
                            WHERE organization_id = $organization AND operation_id = $operation
                              AND commitment_id = $commitment;
                            """;
                        Add(update, "$reason", reason);
                        Add(update, "$updated", Timestamp(now));
                        Add(update, "$organization", org);
                        Add(update, "$operation", operationId);
                        Add(update, "$commitment", commitmentId);
                        update.ExecuteNonQuery();
                        InsertTimeline(
                            connection, transaction, org, operationId,
                            "commitment", commitmentId, "commitment.cancelled", actor,
                            "commitment.cancelled",
                            new Dictionary<string, object?>
                            {
                                ["priorState"] = current.State,
                                ["state"] = CommitmentStates.Cancelled,
                            },
                            now);
                        break;
                    }
                }

                state.OperationId = operationId;
                state.TargetType = "commitment";
                state.TargetId = commitmentId;
                break;
            }
        }
    }
}
