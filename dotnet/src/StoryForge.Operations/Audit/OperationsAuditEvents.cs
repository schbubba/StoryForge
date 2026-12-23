namespace StoryForge.Operations.Audit;

/// <summary>Safe metadata keys approved for one operations audit event.</summary>
public sealed record OperationsAuditEventDefinition(
    string EventType,
    IReadOnlyList<string> RequiredKeys,
    IReadOnlyList<string> OptionalKeys,
    IReadOnlyList<string> ArrayKeys)
{
    public bool Allows(string key) =>
        RequiredKeys.Contains(key, StringComparer.Ordinal)
        || OptionalKeys.Contains(key, StringComparer.Ordinal);
}

/// <summary>
/// The approved Phase 1 mandatory operations audit event names and safe
/// metadata keys from decision 11. Later-phase event families are not included.
/// </summary>
public static class OperationsAuditEvents
{
    public const string OperationsDefinitionPublished = "operations.definition.published";
    public const string OperationsDefinitionDisabled = "operations.definition.disabled";
    public const string OperationCreated = "operation.created";
    public const string OperationUpdated = "operation.updated";
    public const string OperationClosed = "operation.closed";
    public const string OperationCancelled = "operation.cancelled";
    public const string WorkItemCreated = "work_item.created";
    public const string WorkItemAssigned = "work_item.assigned";
    public const string WorkItemReassigned = "work_item.reassigned";
    public const string WorkItemCompleted = "work_item.completed";
    public const string WorkItemCancelled = "work_item.cancelled";
    public const string DecisionRecorded = "decision.recorded";
    public const string OperationLinkCreated = "operation.link.created";
    public const string OperationLinkRemoved = "operation.link.removed";
    public const string OperationRunRequested = "operation.run.requested";
    public const string OperationRunDispatched = "operation.run.dispatched";
    public const string OutboxDispatchFailed = "outbox.dispatch.failed";
    public const string RulePublished = "rule.published";
    public const string RuleEnabled = "rule.enabled";
    public const string RuleDisabled = "rule.disabled";
    public const string TriggerChanged = "trigger.changed";
    public const string AutomationIdentityChanged = "automation.identity.changed";
    public const string RuleActionExecuted = "rule.action.executed";
    public const string RuleActionDenied = "rule.action.denied";
    public const string RuleRunFailed = "rule.run.failed";
    public const string CalendarChanged = "calendar.changed";
    public const string OrganizationTimeZoneChanged = "organization.time_zone.changed";
    public const string CommitmentRiskPolicyChanged = "commitment.risk_policy.changed";
    public const string ResourceChanged = "resource.changed";
    public const string ReservationCreated = "reservation.created";
    public const string ReservationChanged = "reservation.changed";
    public const string ReservationCancelled = "reservation.cancelled";
    public const string IntegrationConnectionChanged = "integration.connection.changed";
    public const string IntegrationGrantChanged = "integration.grant.changed";
    public const string IntegrationEndpointChanged = "integration.endpoint.changed";
    public const string IntegrationEventAccepted = "integration.event.accepted";
    public const string IntegrationEventRejected = "integration.event.rejected";
    public const string IntegrationActionQueued = "integration.action.queued";
    public const string IntegrationActionSucceeded = "integration.action.succeeded";
    public const string IntegrationActionFailed = "integration.action.failed";
    public const string IntegrationActionUnknown = "integration.action.unknown";
    public const string IntegrationActionExceptionResolved = "integration.action.exception.resolved";
    public const string OperationsDataExported = "operations.data.exported";

    public static readonly IReadOnlyList<string> All =
    [
        OperationsDefinitionPublished,
        OperationsDefinitionDisabled,
        OperationCreated,
        OperationUpdated,
        OperationClosed,
        OperationCancelled,
        WorkItemCreated,
        WorkItemAssigned,
        WorkItemReassigned,
        WorkItemCompleted,
        WorkItemCancelled,
        DecisionRecorded,
        OperationLinkCreated,
        OperationLinkRemoved,
        OperationRunRequested,
        OperationRunDispatched,
        OutboxDispatchFailed,
        RulePublished,
        RuleEnabled,
        RuleDisabled,
        TriggerChanged,
        AutomationIdentityChanged,
        RuleActionExecuted,
        RuleActionDenied,
        RuleRunFailed,
        CalendarChanged,
        OrganizationTimeZoneChanged,
        CommitmentRiskPolicyChanged,
        ResourceChanged,
        ReservationCreated,
        ReservationChanged,
        ReservationCancelled,
        IntegrationConnectionChanged,
        IntegrationGrantChanged,
        IntegrationEndpointChanged,
        IntegrationEventAccepted,
        IntegrationEventRejected,
        IntegrationActionQueued,
        IntegrationActionSucceeded,
        IntegrationActionFailed,
        IntegrationActionUnknown,
        IntegrationActionExceptionResolved,
        OperationsDataExported,
    ];

    public static readonly IReadOnlyDictionary<string, OperationsAuditEventDefinition> Definitions =
        BuildDefinitions();

    private static IReadOnlyDictionary<string, OperationsAuditEventDefinition> BuildDefinitions()
    {
        var definitions = new[]
        {
            new OperationsAuditEventDefinition(
                OperationsDefinitionPublished,
                ["definitionKind", "typeKey", "version", "state"],
                [],
                []),
            new OperationsAuditEventDefinition(
                OperationsDefinitionDisabled,
                ["definitionKind", "typeKey", "version", "priorState", "newState"],
                [],
                []),
            new OperationsAuditEventDefinition(
                OperationCreated,
                ["operationId", "operationTypeKey", "typeVersion", "state"],
                [],
                []),
            new OperationsAuditEventDefinition(
                OperationUpdated,
                ["operationId", "changedFields"],
                ["priorState", "newState"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                OperationClosed,
                ["operationId", "priorState"],
                ["state", "outcomeCode"],
                []),
            new OperationsAuditEventDefinition(
                OperationCancelled,
                ["operationId", "priorState", "reasonCode"],
                [],
                []),
            new OperationsAuditEventDefinition(
                WorkItemCreated,
                ["workItemId", "kind", "state"],
                ["operationId", "queueId", "assigneeType", "assigneeId"],
                []),
            new OperationsAuditEventDefinition(
                WorkItemAssigned,
                ["workItemId", "assigneeType", "assigneeId", "priorState", "newState"],
                ["operationId"],
                []),
            new OperationsAuditEventDefinition(
                WorkItemReassigned,
                ["workItemId", "assigneeType", "assigneeId", "state"],
                ["operationId", "priorAssigneeType", "priorAssigneeId"],
                []),
            new OperationsAuditEventDefinition(
                WorkItemCompleted,
                ["workItemId", "criteriaKinds", "state"],
                ["operationId"],
                ["criteriaKinds"]),
            new OperationsAuditEventDefinition(
                WorkItemCancelled,
                ["workItemId", "priorState", "reasonCode"],
                ["operationId"],
                []),
            new OperationsAuditEventDefinition(
                DecisionRecorded,
                ["decisionId", "workItemId", "outcome", "deciderUserId"],
                ["operationId"],
                []),
            new OperationsAuditEventDefinition(
                OperationLinkCreated,
                ["linkId", "sourceType", "sourceId", "targetType", "targetId", "relation"],
                ["targetVersion"],
                []),
            new OperationsAuditEventDefinition(
                OperationLinkRemoved,
                ["linkId", "sourceType", "sourceId", "targetType", "targetId", "relation"],
                ["reasonCode", "targetVersion"],
                []),
            new OperationsAuditEventDefinition(
                OperationRunRequested,
                ["outboxId", "sourceType", "sourceId", "projectId", "workflowId", "workflowVersion", "requestKey"],
                ["operationId", "workItemId"],
                []),
            new OperationsAuditEventDefinition(
                OperationRunDispatched,
                ["outboxId", "runId", "requestKey", "workflowId", "workflowVersion"],
                ["operationId", "workItemId", "sourceType", "sourceId"],
                []),
            new OperationsAuditEventDefinition(
                OutboxDispatchFailed,
                ["outboxId", "sourceType", "sourceId", "reasonCode"],
                ["operationId", "workItemId", "workflowId", "workflowVersion", "requestKey"],
                []),
            new OperationsAuditEventDefinition(
                RulePublished,
                ["ruleId", "version", "triggerKind", "actionKinds", "automationIdentityId"],
                [],
                ["actionKinds"]),
            new OperationsAuditEventDefinition(
                RuleEnabled,
                ["ruleId", "version", "automationIdentityId", "state"],
                [],
                []),
            new OperationsAuditEventDefinition(
                RuleDisabled,
                ["ruleId", "priorState", "newState"],
                ["version"],
                []),
            new OperationsAuditEventDefinition(
                TriggerChanged,
                ["triggerId", "ruleId", "version", "triggerKind", "changedFields"],
                ["priorState", "newState"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                AutomationIdentityChanged,
                ["state"],
                ["priorIdentityId", "newIdentityId"],
                []),
            new OperationsAuditEventDefinition(
                RuleActionExecuted,
                ["ruleId", "version", "ruleRunId", "actionKind", "outcome"],
                ["operationId", "workItemId", "projectId", "outboxId", "runId",
                 "targetType", "targetId"],
                []),
            new OperationsAuditEventDefinition(
                RuleActionDenied,
                ["ruleId", "version", "ruleRunId", "actionKind", "reasonCode"],
                ["operationId", "workItemId", "projectId", "targetType", "targetId"],
                []),
            new OperationsAuditEventDefinition(
                RuleRunFailed,
                ["ruleId", "version", "ruleRunId", "reasonCode"],
                ["triggerId", "eventId", "actionKind", "operationId"],
                []),
            new OperationsAuditEventDefinition(
                CalendarChanged,
                ["calendarId", "changeType"],
                ["timeZone", "changedFields"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                OrganizationTimeZoneChanged,
                ["priorTimeZone", "timeZone"],
                [],
                []),
            new OperationsAuditEventDefinition(
                CommitmentRiskPolicyChanged,
                ["operationTypeKey", "atRiskLeadSeconds", "requireIncompleteWork"],
                ["changedFields"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                ResourceChanged,
                ["changeType"],
                ["resourceId", "resourceTypeId", "capacityShape", "changedFields", "version"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                ReservationCreated,
                ["reservationSetId", "status", "resourceCount"],
                ["operationId", "commitmentId", "workItemId", "version"],
                []),
            new OperationsAuditEventDefinition(
                ReservationChanged,
                ["reservationSetId", "priorStatus", "newStatus"],
                ["changeType", "version", "operationId", "commitmentId", "workItemId"],
                []),
            new OperationsAuditEventDefinition(
                ReservationCancelled,
                ["reservationSetId", "priorStatus", "status"],
                ["reasonCode", "version", "operationId", "commitmentId", "workItemId"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationConnectionChanged,
                ["changeType"],
                ["connectionId", "adapterKind", "changedFields", "version"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                IntegrationGrantChanged,
                ["changeType", "grantId", "connectionId"],
                ["granteeType", "granteeId", "changedFields", "version"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                IntegrationEndpointChanged,
                ["changeType", "endpointId", "connectionId"],
                ["mappingType", "changedFields", "version"],
                ["changedFields"]),
            new OperationsAuditEventDefinition(
                IntegrationEventAccepted,
                ["endpointId", "connectionId", "receiptId", "outcome"],
                ["providerEventId", "businessEventId", "mappingType"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationEventRejected,
                ["reasonCode"],
                ["endpointId", "connectionId", "providerEventId", "receiptId"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationActionQueued,
                ["actionId", "connectionId", "operation", "idempotencyKey"],
                ["ruleId", "sourceType", "sourceId"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationActionSucceeded,
                ["actionId", "connectionId", "operation", "attempts"],
                ["externalId", "freshnessAt", "responseStatus"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationActionFailed,
                ["actionId", "connectionId", "operation", "reasonCode", "attempts"],
                ["final", "exceptionWorkItemId"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationActionUnknown,
                ["actionId", "connectionId", "operation", "reasonCode", "exceptionWorkItemId"],
                ["attempts"],
                []),
            new OperationsAuditEventDefinition(
                IntegrationActionExceptionResolved,
                ["exceptionId", "actionId", "workItemId", "resolutionCode"],
                [],
                []),
            new OperationsAuditEventDefinition(
                OperationsDataExported,
                ["dataset", "format", "rowCount", "truncated"],
                ["limit", "from", "to"],
                []),
        };

        return definitions.ToDictionary(
            definition => definition.EventType,
            StringComparer.Ordinal);
    }
}
