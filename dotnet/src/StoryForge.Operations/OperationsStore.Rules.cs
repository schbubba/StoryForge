using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public RuleRecord CreateRule(
        string organizationId,
        RuleDraft draft,
        string? ownerUserId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var recordFields = LoadRecordFieldLookup(connection, transaction, organizationId);
            var normalized = RuleDefinitionValidator.Normalize(draft, recordFields);
            var ruleId = OperationsIds.NewRule();
            var triggerId = OperationsIds.NewTrigger();
            var version = 1;
            var name = normalized.Name ?? "Rule";
            InsertRuleRow(
                connection,
                transaction,
                organizationId,
                ruleId,
                ownerUserId,
                name,
                normalized.Description,
                RuleStates.Disabled,
                version,
                now);
            InsertRuleVersionRow(
                connection,
                transaction,
                organizationId,
                ruleId,
                version,
                name,
                normalized.Description,
                normalized,
                now);
            InsertTriggerRow(
                connection,
                transaction,
                triggerId,
                organizationId,
                ruleId,
                version,
                normalized.Trigger!.Kind!,
                enabled: false,
                now);
            var created = ReadRule(
                connection, transaction, organizationId, ruleId, version)
                ?? throw new OperationsConflictException(
                    "The rule could not be read after creation.");
            transaction.Commit();
            return created;
        }
    }

    public RuleRecord? CreateRuleVersion(
        string organizationId,
        string ruleId,
        RuleDraft draft,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRuleRow(connection, transaction, organizationId, ruleId);
            if (current is null)
            {
                return null;
            }

            EnsureUpdatedAt(current.Value.UpdatedAt, expectedUpdatedAt);
            var recordFields = LoadRecordFieldLookup(connection, transaction, organizationId);
            var normalized = RuleDefinitionValidator.Normalize(draft, recordFields);
            var version = current.Value.CurrentVersion + 1;
            var name = normalized.Name ?? current.Value.Name;
            var description = normalized.Description ?? current.Value.Description;
            InsertRuleVersionRow(
                connection,
                transaction,
                organizationId,
                ruleId,
                version,
                name,
                description,
                normalized,
                now);
            var newTriggerId = OperationsIds.NewTrigger();
            var enabledForVersion = string.Equals(
                current.Value.Status, RuleStates.Enabled, StringComparison.Ordinal);
            InsertTriggerRow(
                connection,
                transaction,
                newTriggerId,
                organizationId,
                ruleId,
                version,
                normalized.Trigger!.Kind!,
                enabledForVersion,
                now);
            InitializeTriggerSchedule(
                connection,
                transaction,
                organizationId,
                newTriggerId,
                ruleId,
                version,
                normalized.Trigger!,
                normalized.Actions ?? [],
                normalized.Conditions ?? [],
                enabledForVersion,
                now);
            using (var disableOld = connection.CreateCommand())
            {
                disableOld.Transaction = transaction;
                disableOld.CommandText = """
                    UPDATE triggers
                    SET enabled = 0,
                        status = CASE WHEN status IN ('due', 'running')
                            THEN 'cancelled' ELSE 'disabled' END,
                        next_due_at = NULL,
                        lease_token = NULL,
                        lease_expires_at = NULL,
                        updated_at = $now
                    WHERE organization_id = $organization AND rule_id = $rule
                      AND rule_version <> $version;
                    """;
                Add(disableOld, "$now", Timestamp(now));
                Add(disableOld, "$organization", organizationId);
                Add(disableOld, "$rule", ruleId);
                Add(disableOld, "$version", version);
                disableOld.ExecuteNonQuery();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rules
                    SET name = $name,
                        description = $description,
                        current_version = $version,
                        updated_at = $now
                    WHERE organization_id = $organization AND rule_id = $rule;
                    """;
                Add(update, "$name", name);
                Add(update, "$description", description);
                Add(update, "$version", version);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$rule", ruleId);
                update.ExecuteNonQuery();
            }

            var created = ReadRule(
                connection, transaction, organizationId, ruleId, version)
                ?? throw new OperationsConflictException(
                    "The rule version could not be read after creation.");
            transaction.Commit();
            return created;
        }
    }

    public RuleRecord? SetRuleStatus(
        string organizationId,
        string ruleId,
        bool enabled,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRule(connection, transaction, organizationId, ruleId, null);
            if (current is null)
            {
                return null;
            }

            EnsureUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var target = enabled ? RuleStates.Enabled : RuleStates.Disabled;
            if (string.Equals(current.Status, target, StringComparison.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The rule is already {(enabled ? "enabled" : "disabled")}.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rules
                    SET status = $status, updated_at = $now
                    WHERE organization_id = $organization AND rule_id = $rule;
                    """;
                Add(update, "$status", target);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$rule", ruleId);
                update.ExecuteNonQuery();
            }

            using (var trigger = connection.CreateCommand())
            {
                trigger.Transaction = transaction;
                trigger.CommandText = """
                    UPDATE triggers
                    SET enabled = $enabled, updated_at = $now
                    WHERE organization_id = $organization AND rule_id = $rule
                      AND rule_version = $version;
                    """;
                Add(trigger, "$enabled", enabled ? 1 : 0);
                Add(trigger, "$now", Timestamp(now));
                Add(trigger, "$organization", organizationId);
                Add(trigger, "$rule", ruleId);
                Add(trigger, "$version", current.CurrentVersion);
                trigger.ExecuteNonQuery();
            }

            InitializeTriggerSchedule(
                connection,
                transaction,
                organizationId,
                current.Trigger.TriggerId,
                ruleId,
                current.CurrentVersion,
                current.Trigger.Definition,
                current.Actions,
                current.Conditions,
                enabled,
                now);

            var updated = ReadRule(
                connection, transaction, organizationId, ruleId, null)
                ?? throw new OperationsConflictException(
                    "The rule could not be read after its state changed.");
            transaction.Commit();
            return updated;
        }
    }

    public RuleRecord? GetRule(
        string organizationId,
        string ruleId,
        int? version = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        if (version is not null and <= 0)
        {
            throw new OperationsValidationException("version must be positive.");
        }

        lock (_gate)
        {
            using var connection = Open();
            return ReadRule(connection, null, organizationId, ruleId, version);
        }
    }

    public IReadOnlyList<RuleSummaryRecord> ListRules(
        string organizationId,
        string? status = null)
    {
        RequireOrganization(organizationId);
        var cleanStatus = string.IsNullOrWhiteSpace(status)
            ? null
            : status.Trim();
        if (cleanStatus is not null && !RuleStates.IsValid(cleanStatus))
        {
            throw new OperationsValidationException(
                "status must be enabled or disabled.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT r.rule_id, r.organization_id, r.owner_user_id, r.name,
                       r.description, r.status, r.current_version,
                       t.trigger_id, t.kind, v.automation_identity_id,
                       r.created_at, r.updated_at
                FROM rules r
                JOIN triggers t
                  ON t.organization_id = r.organization_id
                 AND t.rule_id = r.rule_id
                 AND t.rule_version = r.current_version
                JOIN rule_versions v
                  ON v.organization_id = r.organization_id
                 AND v.rule_id = r.rule_id
                 AND v.version = r.current_version
                WHERE r.organization_id = $organization
                  AND ($status IS NULL OR r.status = $status)
                ORDER BY r.created_at, r.rule_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", cleanStatus);
            using var reader = command.ExecuteReader();
            var items = new List<RuleSummaryRecord>();
            while (reader.Read())
            {
                items.Add(new RuleSummaryRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    ParseTimestamp(reader.GetString(10)),
                    ParseTimestamp(reader.GetString(11))));
            }

            return items;
        }
    }

    public IReadOnlyList<RuleTriggerRecord> ListTriggers(
        string organizationId,
        string? ruleId = null,
        string? kind = null)
    {
        RequireOrganization(organizationId);
        if (!string.IsNullOrWhiteSpace(ruleId))
        {
            RequireIdentifier(ruleId.Trim(), "ruleId");
        }

        var cleanKind = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim();
        if (cleanKind is not null && !RuleTriggerKinds.IsValid(cleanKind))
        {
            throw new OperationsValidationException("kind must be event or time.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {TriggerColumns}, v.trigger_json
                FROM triggers t
                JOIN rule_versions v
                  ON v.organization_id = t.organization_id
                 AND v.rule_id = t.rule_id
                 AND v.version = t.rule_version
                WHERE t.organization_id = $organization
                  AND ($rule IS NULL OR t.rule_id = $rule)
                  AND ($kind IS NULL OR t.kind = $kind)
                ORDER BY t.created_at, t.trigger_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$rule", string.IsNullOrWhiteSpace(ruleId) ? null : ruleId.Trim());
            Add(command, "$kind", cleanKind);
            using var reader = command.ExecuteReader();
            var items = new List<RuleTriggerRecord>();
            while (reader.Read())
            {
                items.Add(ReadTriggerRecord(reader));
            }

            return items;
        }
    }

    public RuleTriggerRecord? GetTrigger(string organizationId, string triggerId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {TriggerColumns}, v.trigger_json
                FROM triggers t
                JOIN rule_versions v
                  ON v.organization_id = t.organization_id
                 AND v.rule_id = t.rule_id
                 AND v.version = t.rule_version
                WHERE t.organization_id = $organization AND t.trigger_id = $trigger;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadTriggerRecord(reader) : null;
        }
    }

    public RuleRecord ValidateRuleDraft(string organizationId, RuleDraft draft)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var recordFields = LoadRecordFieldLookup(connection, transaction, organizationId);
            var normalized = RuleDefinitionValidator.Normalize(draft, recordFields);
            transaction.Rollback();
            return new RuleRecord(
                string.Empty,
                organizationId,
                null,
                normalized.Name ?? "Rule",
                normalized.Description,
                RuleStates.Disabled,
                1,
                1,
                new RuleTriggerRecord(
                    string.Empty,
                    organizationId,
                    string.Empty,
                    1,
                    normalized.Trigger!.Kind!,
                    false,
                    normalized.Trigger,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow),
                normalized.Conditions ?? [],
                normalized.Actions ?? [],
                normalized.AutomationIdentityId!,
                normalized.CatalogueVersion!,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);
        }
    }

    public RuleDryRunResult? DryRunRule(
        string organizationId,
        string ruleId,
        int? version,
        RuleSampleEvent sampleEvent,
        DateTimeOffset? evaluationNow,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        var rule = GetRule(organizationId, ruleId, version);
        if (rule is null)
        {
            return null;
        }

        var normalizedSample = RuleDefinitionValidator.NormalizeSampleEvent(sampleEvent);
        var evaluationTime = (evaluationNow ?? now).ToUniversalTime();
        var state = BuildRuleSampleState(organizationId, normalizedSample);
        return RuleDryRunEvaluator.Evaluate(rule, normalizedSample, evaluationTime, state);
    }

    public bool RuleOperationTransitionAllowed(
        string organizationId, string operationId, string targetState)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var operation = GetOperation(organizationId, operationId);
        if (operation is null)
        {
            return false;
        }

        var definition = GetOperationType(
            organizationId, operation.OperationTypeKey, operation.OperationTypeVersion);
        return definition is not null
            && string.Equals(definition.State, OperationsDefinitionStates.Published,
                StringComparison.Ordinal)
            && targetState is not (OperationStates.Closed or OperationStates.Cancelled)
            && definition.Schema.Transitions.TryGetValue(operation.State, out var targets)
            && targets.Contains(targetState, StringComparer.Ordinal);
    }

    public bool RuleRecordTransitionAllowed(
        string organizationId, string recordId, string targetState)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(recordId, "recordId");
        string? recordTypeKey = null;
        int recordTypeVersion = 0;
        string? state = null;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT record_type_key, record_type_version, state
                FROM records
                WHERE organization_id = $organization AND record_id = $record;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$record", recordId);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                recordTypeKey = reader.GetString(0);
                recordTypeVersion = reader.GetInt32(1);
                state = reader.GetString(2);
            }
        }

        if (recordTypeKey is null || state is null)
        {
            return false;
        }

        var definition = GetRecordType(organizationId, recordTypeKey, recordTypeVersion);
        return definition is not null
            && string.Equals(definition.State, OperationsDefinitionStates.Published,
                StringComparison.Ordinal)
            && definition.Schema.Transitions.TryGetValue(state, out var targets)
            && targets.Contains(targetState, StringComparer.Ordinal);
    }
}
