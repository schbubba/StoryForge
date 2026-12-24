using System.Text.Json;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionEvent(
        RuleActionContext context,
        RuleActionState state)
    {
        var connection = context.Connection;
        var transaction = context.Transaction;
        var org = context.OrganizationId;
        var ruleRunId = context.RuleRunId;
        var ruleId = context.RuleId;
        var action = context.Action;
        var fields = context.Fields;
        var target = context.Target;
        var now = context.Now;

        if (action.Kind != "event.emit")
        {
            return;
        }

        var subjectType = RequiredString(fields, "subjectType");
        var subjectId = RequiredString(fields, "subjectId");
        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        var conditionKey = RequiredString(fields, "conditionKey");
        var attentionType = RequiredString(fields, "attentionType");
        var severity = RequiredString(fields, "severity");
        RequireEventReference(conditionKey, "conditionKey");
        RequireEventReference(attentionType, "attentionType");
        if (!RuleNotificationValues.IsValidSeverity(severity))
        {
            throw new OperationsValidationException("severity is invalid.");
        }

        var eventKey = $"notif:{conditionKey}:{subjectType}:{subjectId}";
        if (eventKey.Length > 256)
        {
            throw new OperationsValidationException("event key is too long.");
        }

        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["conditionKey"] = conditionKey,
            ["attentionType"] = attentionType,
            ["severity"] = severity,
            ["ruleId"] = ruleId,
            ["ruleRunId"] = ruleRunId,
        }, OperationsJson.Options);
        var notificationEventId = InsertBusinessEvent(
            connection, transaction, org, "notification.requested",
            subjectType, subjectId, BusinessEventSources.Internal,
            ruleRunId, eventKey, payloadJson, now);
        if (notificationEventId is not null)
        {
            QueueNotificationActionsInTransaction(
                connection, transaction, org, ruleId,
                notificationEventId, eventKey, subjectType, subjectId,
                payloadJson, now);
        }

        state.TargetType = subjectType;
        state.TargetId = subjectId;
        state.OperationId = ResultString(target, "operationId");
    }
}
