using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public bool RuleTargetExists(string organizationId, string targetType, string targetId)
    {
        RequireOrganization(organizationId);
        var (table, column) = targetType switch
        {
            "operation" => ("operations", "operation_id"),
            "work_item" => ("work_items", "work_item_id"),
            "record" => ("records", "record_id"),
            "commitment" => ("commitments", "commitment_id"),
            "team" => ("teams", "team_id"),
            "queue" => ("queues", "queue_id"),
            "party" => ("parties", "party_id"),
            _ => throw new OperationsValidationException(
                $"Target type '{targetType}' is not a rule target."),
        };
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT 1 FROM {table}
                WHERE organization_id = $organization AND {column} = $id
                LIMIT 1;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", targetId);
            return command.ExecuteScalar() is not null;
        }
    }

    public void RollbackRuleCreation(string organizationId, string ruleId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            SetBusinessEventMaintenance(connection, transaction, true);
            try
            {
                using (var fires = connection.CreateCommand())
                {
                    fires.Transaction = transaction;
                    fires.CommandText = """
                        DELETE FROM trigger_fires
                        WHERE organization_id = $organization
                          AND trigger_id IN (
                              SELECT trigger_id FROM triggers
                              WHERE organization_id = $organization AND rule_id = $rule);
                        """;
                    Add(fires, "$organization", organizationId);
                    Add(fires, "$rule", ruleId);
                    fires.ExecuteNonQuery();
                }

                using var trigger = connection.CreateCommand();
                trigger.Transaction = transaction;
                trigger.CommandText =
                    "DELETE FROM triggers WHERE organization_id = $organization AND rule_id = $rule;";
                Add(trigger, "$organization", organizationId);
                Add(trigger, "$rule", ruleId);
                trigger.ExecuteNonQuery();
                using var version = connection.CreateCommand();
                version.Transaction = transaction;
                version.CommandText =
                    "DELETE FROM rule_versions WHERE organization_id = $organization AND rule_id = $rule;";
                Add(version, "$organization", organizationId);
                Add(version, "$rule", ruleId);
                version.ExecuteNonQuery();
                using var rule = connection.CreateCommand();
                rule.Transaction = transaction;
                rule.CommandText =
                    "DELETE FROM rules WHERE organization_id = $organization AND rule_id = $rule;";
                Add(rule, "$organization", organizationId);
                Add(rule, "$rule", ruleId);
                rule.ExecuteNonQuery();
            }
            finally
            {
                SetBusinessEventMaintenance(connection, transaction, false);
            }

            transaction.Commit();
        }
    }

    public void RollbackRuleVersion(
        string organizationId,
        string ruleId,
        int version,
        int priorCurrentVersion,
        string priorName,
        string? priorDescription,
        DateTimeOffset priorUpdatedAt)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            SetBusinessEventMaintenance(connection, transaction, true);
            try
            {
                using (var fires = connection.CreateCommand())
                {
                    fires.Transaction = transaction;
                    fires.CommandText = """
                        DELETE FROM trigger_fires
                        WHERE organization_id = $organization
                          AND trigger_id IN (
                              SELECT trigger_id FROM triggers
                              WHERE organization_id = $organization AND rule_id = $rule
                                AND rule_version = $version);
                        """;
                    Add(fires, "$organization", organizationId);
                    Add(fires, "$rule", ruleId);
                    Add(fires, "$version", version);
                    fires.ExecuteNonQuery();
                }

                using var trigger = connection.CreateCommand();
                trigger.Transaction = transaction;
                trigger.CommandText = """
                    DELETE FROM triggers
                    WHERE organization_id = $organization AND rule_id = $rule
                      AND rule_version = $version;
                    """;
                Add(trigger, "$organization", organizationId);
                Add(trigger, "$rule", ruleId);
                Add(trigger, "$version", version);
                trigger.ExecuteNonQuery();
                using var deleteVersion = connection.CreateCommand();
                deleteVersion.Transaction = transaction;
                deleteVersion.CommandText = """
                    DELETE FROM rule_versions
                    WHERE organization_id = $organization AND rule_id = $rule
                      AND version = $version;
                    """;
                Add(deleteVersion, "$organization", organizationId);
                Add(deleteVersion, "$rule", ruleId);
                Add(deleteVersion, "$version", version);
                deleteVersion.ExecuteNonQuery();
                using var updateRule = connection.CreateCommand();
                updateRule.Transaction = transaction;
                updateRule.CommandText = """
                    UPDATE rules
                    SET name = $name,
                        description = $description,
                        current_version = $version,
                        updated_at = $updated
                    WHERE organization_id = $organization AND rule_id = $rule;
                    """;
                Add(updateRule, "$name", priorName);
                Add(updateRule, "$description", priorDescription);
                Add(updateRule, "$version", priorCurrentVersion);
                Add(updateRule, "$updated", Timestamp(priorUpdatedAt));
                Add(updateRule, "$organization", organizationId);
                Add(updateRule, "$rule", ruleId);
                updateRule.ExecuteNonQuery();
                using var restoreTrigger = connection.CreateCommand();
                restoreTrigger.Transaction = transaction;
                restoreTrigger.CommandText = """
                    UPDATE triggers
                    SET enabled = (
                        SELECT CASE WHEN status = 'enabled' THEN 1 ELSE 0 END
                        FROM rules WHERE organization_id = $organization AND rule_id = $rule),
                        status = CASE WHEN (
                            SELECT status FROM rules
                            WHERE organization_id = $organization AND rule_id = $rule) = 'enabled'
                            THEN 'scheduled' ELSE 'disabled' END,
                        updated_at = $updated
                    WHERE organization_id = $organization AND rule_id = $rule
                      AND rule_version = $version;
                    """;
                Add(restoreTrigger, "$updated", Timestamp(priorUpdatedAt));
                Add(restoreTrigger, "$organization", organizationId);
                Add(restoreTrigger, "$rule", ruleId);
                Add(restoreTrigger, "$version", priorCurrentVersion);
                restoreTrigger.ExecuteNonQuery();
            }
            finally
            {
                SetBusinessEventMaintenance(connection, transaction, false);
            }

            transaction.Commit();
        }
    }

    public void RollbackRuleStatus(
        string organizationId,
        string ruleId,
        string priorStatus,
        DateTimeOffset priorUpdatedAt)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        if (!RuleStates.IsValid(priorStatus))
        {
            throw new OperationsValidationException("priorStatus is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRuleRow(connection, transaction, organizationId, ruleId);
            if (current is null)
            {
                return;
            }

            using (var trigger = connection.CreateCommand())
            {
                trigger.Transaction = transaction;
                trigger.CommandText = """
                    UPDATE triggers
                    SET enabled = $enabled, updated_at = $updated
                    WHERE organization_id = $organization AND rule_id = $rule
                      AND rule_version = $version;
                    """;
                Add(trigger, "$enabled",
                    string.Equals(priorStatus, RuleStates.Enabled, StringComparison.Ordinal)
                        ? 1
                        : 0);
                Add(trigger, "$updated", Timestamp(priorUpdatedAt));
                Add(trigger, "$organization", organizationId);
                Add(trigger, "$rule", ruleId);
                Add(trigger, "$version", current.Value.CurrentVersion);
                trigger.ExecuteNonQuery();
            }

            using (var rule = connection.CreateCommand())
            {
                rule.Transaction = transaction;
                rule.CommandText = """
                    UPDATE rules
                    SET status = $status, updated_at = $updated
                    WHERE organization_id = $organization AND rule_id = $rule;
                    """;
                Add(rule, "$status", priorStatus);
                Add(rule, "$updated", Timestamp(priorUpdatedAt));
                Add(rule, "$organization", organizationId);
                Add(rule, "$rule", ruleId);
                rule.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

}
