using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionOperation(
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

        if (action.Kind != "operation.transition")
        {
            return;
        }

        var operationId = RequiredString(target, "operationId");
        var current = ReadOperationRow(connection, transaction, org, operationId)
            ?? throw new OperationsValidationException("target.missing");
        if (OperationPriorities.IsTerminal(current.State))
        {
            throw new OperationsConflictException("terminal");
        }

        var next = PlannedString(fields, "targetState")?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(next, 64))
        {
            throw new OperationsValidationException("state is required.");
        }

        if (next is OperationStates.Closed or OperationStates.Cancelled)
        {
            throw new OperationsConflictException("state.invalid");
        }

        var definition = GetOperationTypeVersion(
            connection, transaction, org,
            current.OperationTypeKey, current.OperationTypeVersion)
            ?? throw new InvalidOperationException("The operation definition version is missing.");
        if (!definition.Schema.States.Contains(next, StringComparer.Ordinal))
        {
            throw new OperationsValidationException("state is not declared by the operation type.");
        }

        if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
            || !allowed.Contains(next, StringComparer.Ordinal))
        {
            throw new OperationsConflictException("transition.invalid");
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE operations
                SET state = $state, updated_at = $updated
                WHERE organization_id = $organization AND operation_id = $id;
                """;
            Add(update, "$state", next);
            Add(update, "$updated", Timestamp(now));
            Add(update, "$organization", org);
            Add(update, "$id", operationId);
            update.ExecuteNonQuery();
        }

        InsertTimeline(
            connection, transaction, org, operationId,
            "operation", operationId, "operation.state_changed", actor,
            "operation.updated",
            new Dictionary<string, object?>
            {
                ["priorState"] = current.State,
                ["newState"] = next,
            },
            now);
        state.OperationId = operationId;
        state.TargetId = operationId;
    }
}
