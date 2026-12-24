using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public RuleNotificationEmitResult EmitRuleNotificationEvent(
        string organizationId,
        string subjectType,
        string subjectId,
        string conditionKey,
        string attentionType,
        string severity,
        string ruleId,
        string ruleRunId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventReference(conditionKey, "conditionKey");
        RequireEventReference(attentionType, "attentionType");
        if (!RuleNotificationValues.IsValidSeverity(severity))
        {
            throw new OperationsValidationException(
                "severity must be low, normal, high or urgent.");
        }

        RequireIdentifier(ruleId, "ruleId");
        RequireIdentifier(ruleRunId, "ruleRunId");
        var eventKey = $"notif:{conditionKey}:{subjectType}:{subjectId}";
        if (eventKey.Length > 256)
        {
            throw new OperationsValidationException("The notification event key is too long.");
        }

        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["conditionKey"] = conditionKey,
            ["attentionType"] = attentionType,
            ["severity"] = severity,
            ["ruleId"] = ruleId,
            ["ruleRunId"] = ruleRunId,
        }, OperationsJson.Options);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var eventId = InsertBusinessEvent(
                connection,
                transaction,
                organizationId,
                "notification.requested",
                subjectType,
                subjectId,
                BusinessEventSources.Internal,
                ruleRunId,
                eventKey,
                payloadJson,
                now);
            transaction.Commit();
            return new RuleNotificationEmitResult(eventId, eventId is not null);
        }
    }

    public OutboxRunRequestCreateResult? CreateRuleRunRequest(
        string organizationId,
        string ruleRunId,
        int actionIndex,
        string projectId,
        string workflowId,
        string workflowVersion,
        string inputsJson,
        string serviceIdentityId,
        string? operationId,
        string? workItemId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        var project = RequireRunToken(projectId, "projectId");
        var workflow = RequireRunToken(workflowId, "workflowId");
        var version = RequireRunToken(workflowVersion, "workflowVersion");
        var inputs = NormalizeRunJson(inputsJson, "inputs", allowNull: false)!;
        RequireIdentifier(serviceIdentityId, "serviceIdentityId");
        var op = OptionalIdentifier(operationId, "operationId");
        var work = OptionalIdentifier(workItemId, "workItemId");
        var requestKey = $"rule:{ruleRunId}:{actionIndex}";
        var outboxId = OperationsIds.NewOutboxRequest();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var ownerCheck = connection.CreateCommand())
            {
                ownerCheck.Transaction = transaction;
                ownerCheck.CommandText = """
                    SELECT 1 FROM rule_runs
                    WHERE organization_id = $organization AND rule_run_id = $run;
                    """;
                Add(ownerCheck, "$organization", organizationId);
                Add(ownerCheck, "$run", ruleRunId);
                if (ownerCheck.ExecuteScalar() is null)
                {
                    transaction.Commit();
                    return null;
                }
            }

            if (ReadOutboxByRequestKey(
                    connection, transaction, organizationId, requestKey) is { } existing)
            {
                transaction.Commit();
                return new OutboxRunRequestCreateResult(existing, false, null, null);
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO operations_outbox (
                        organization_id, outbox_id, source_type, source_id,
                        operation_id, work_item_id, project_id, workflow_id,
                        workflow_version, inputs_json, provider, model,
                        connections_json, request_key, actor_type, actor_id,
                        actor_name, actor_user_id, actor_service_identity_id,
                        actor_agent_id, actor_scopes_json, status, attempts,
                        lease_owner, lease_expires_at, next_attempt_at,
                        last_error, run_id, created_at, updated_at, dispatched_at)
                    VALUES (
                        $organization, $outbox, 'operation', $source,
                        $operation, $workItem, $project, $workflow,
                        $version, $inputs, NULL, NULL,
                        NULL, $requestKey, 'service', $actor,
                        $actorName, NULL, $actorService,
                        NULL, '["read","run"]', 'pending', 0,
                        NULL, NULL, $now,
                        NULL, NULL, $now, $now, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$outbox", outboxId);
                Add(insert, "$source", ruleRunId);
                Add(insert, "$operation", op);
                Add(insert, "$workItem", work);
                Add(insert, "$project", project);
                Add(insert, "$workflow", workflow);
                Add(insert, "$version", version);
                Add(insert, "$inputs", inputs);
                Add(insert, "$requestKey", requestKey);
                Add(insert, "$actor", serviceIdentityId);
                Add(insert, "$actorName", serviceIdentityId);
                Add(insert, "$actorService", serviceIdentityId);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            var created = ReadOutboxRow(connection, transaction, organizationId, outboxId)!;
            transaction.Commit();
            return new OutboxRunRequestCreateResult(created, true, null, null);
        }
    }
}
