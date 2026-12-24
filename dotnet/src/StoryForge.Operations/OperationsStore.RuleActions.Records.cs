using System.Text.Json;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionRecord(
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

        if (action.Kind is not ("record.update" or "record.transition"))
        {
            return;
        }

        var recordId = RequiredString(target, "recordId");
        var current = ReadRecordRow(connection, transaction, org, recordId)
            ?? throw new OperationsValidationException("target.missing");
        var definition = GetRecordTypeVersion(
            connection, transaction, org,
            current.RecordTypeKey, current.RecordTypeVersion)
            ?? throw new InvalidOperationException("The record type version is missing.");
        if (!string.Equals(
                definition.State, OperationsDefinitionStates.Published, StringComparison.Ordinal))
        {
            throw new OperationsConflictException("definition.disabled");
        }

        var fieldsJson = current.FieldsJson;
        var nextStateValue = current.State;
        if (action.Kind == "record.update")
        {
            if (fields.ValueKind != JsonValueKind.Object || !fields.EnumerateObject().Any())
            {
                throw new OperationsValidationException("action.invalid-fields");
            }

            fieldsJson = OperationsPayloadValidator.Validate(
                definition.Schema.Fields, fields, "data").Json;
        }
        else
        {
            var next = PlannedString(fields, "targetState");
            if (string.IsNullOrWhiteSpace(next)
                || !definition.Schema.States.Contains(next, StringComparer.Ordinal))
            {
                throw new OperationsValidationException("state is not declared by the record type.");
            }

            if (!string.Equals(next, current.State, StringComparison.Ordinal))
            {
                if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                    || !allowed.Contains(next, StringComparer.Ordinal))
                {
                    throw new OperationsConflictException("transition.invalid");
                }

                nextStateValue = next;
            }
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE records
                SET state = $state, fields_json = $fields, updated_at = $updated
                WHERE organization_id = $organization AND record_id = $record
                  AND operation_id = $operation;
                """;
            Add(update, "$state", nextStateValue);
            Add(update, "$fields", fieldsJson);
            Add(update, "$updated", Timestamp(now));
            Add(update, "$organization", org);
            Add(update, "$record", recordId);
            Add(update, "$operation", current.OperationId);
            update.ExecuteNonQuery();
        }

        InsertTimeline(
            connection, transaction, org, current.OperationId,
            "record", recordId, "record.updated", actor, "record.updated",
            new Dictionary<string, object?> { ["changedFields"] = new[] { "fields" } },
            now);
        state.OperationId = current.OperationId;
        state.TargetType = "record";
        state.TargetId = recordId;
    }
}
