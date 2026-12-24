using System.Text.Json;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionWorkflow(
        RuleActionContext context,
        RuleActionState state)
    {
        var connection = context.Connection;
        var transaction = context.Transaction;
        var org = context.OrganizationId;
        var ruleRunId = context.RuleRunId;
        var identityId = context.IdentityId;
        var action = context.Action;
        var fields = context.Fields;
        var target = context.Target;
        var now = context.Now;

        if (action.Kind != "workflow.run.request")
        {
            return;
        }

        var projectId = RequiredString(target, "projectId");
        var workflowId = RequiredString(fields, "workflowId");
        var workflowVersion = RequiredString(fields, "workflowVersion");
        var inputsJson = action.Inputs.ValueKind == JsonValueKind.Object
            ? action.Inputs.GetRawText() : "{}";
        var requestKey = $"rule:{ruleRunId}:{action.Index}";
        var existing = ReadOutboxByRequestKey(
            connection, transaction, org, requestKey);
        string outboxId;
        if (existing is not null)
        {
            outboxId = existing.OutboxId;
        }
        else
        {
            outboxId = OperationsIds.NewOutboxRequest();
            using var insert = connection.CreateCommand();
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
            Add(insert, "$organization", org);
            Add(insert, "$outbox", outboxId);
            Add(insert, "$source", ruleRunId);
            Add(insert, "$operation", OptionalIdentifier(
                PlannedString(target, "operationId"), "operationId"));
            Add(insert, "$workItem", OptionalIdentifier(
                PlannedString(target, "workItemId"), "workItemId"));
            Add(insert, "$project", projectId);
            Add(insert, "$workflow", workflowId);
            Add(insert, "$version", workflowVersion);
            Add(insert, "$inputs", inputsJson);
            Add(insert, "$requestKey", requestKey);
            Add(insert, "$actor", identityId);
            Add(insert, "$actorName", identityId);
            Add(insert, "$actorService", identityId);
            Add(insert, "$now", Timestamp(now));
            insert.ExecuteNonQuery();
        }

        state.ProjectId = projectId;
        state.OutboxId = outboxId;
        state.TargetType = "outbox";
        state.TargetId = outboxId;
    }
}
