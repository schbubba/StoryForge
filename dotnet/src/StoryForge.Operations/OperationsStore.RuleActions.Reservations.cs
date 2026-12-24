namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionReservation(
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

        if (action.Kind != "reservation.request")
        {
            return;
        }

        var resourceId = RequiredString(target, "resourceId");
        var startAt = PlannedTimestamp(fields, "startAt")
            ?? throw new OperationsValidationException("action.invalid-fields");
        var endAt = PlannedTimestamp(fields, "endAt")
            ?? throw new OperationsValidationException("action.invalid-fields");
        var quantity = PlannedInteger(fields, "quantity", 1, 1, 100000);
        var holdMinutes = PlannedInteger(fields, "holdMinutes", 15, 1, 10080);
        var operation = OptionalIdentifier(
            PlannedString(target, "operationId"), "operationId");
        var commitment = OptionalIdentifier(
            PlannedString(target, "commitmentId"), "commitmentId");
        var workItem = OptionalIdentifier(
            PlannedString(target, "workItemId"), "workItemId");
        var held = HoldReservationSetInTransaction(
            connection,
            transaction,
            org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(resourceId, startAt, endAt, quantity)],
                operation,
                commitment,
                workItem,
                holdMinutes),
            actor,
            now);
        state.ReservationSetId = held.ReservationSetId;
        state.OperationId = held.OperationId;
        state.WorkItemId = workItem;
        state.TargetType = "reservation";
        state.TargetId = held.ReservationSetId;
    }
}
