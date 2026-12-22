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

    private Dictionary<string, JsonElement> BuildRuleSampleState(
        string organizationId,
        RuleSampleEvent sample)
    {
        var state = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void Put(string path, object? value)
        {
            if (value is null)
            {
                return;
            }

            state[path] = JsonSerializer.SerializeToElement(value, OperationsJson.Options);
        }

        void PutOperation(string? operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
            {
                return;
            }

            var operation = GetOperation(organizationId, operationId);
            if (operation is null)
            {
                return;
            }

            Put("operation.id", operation.OperationId);
            Put("operation.operationTypeKey", operation.OperationTypeKey);
            Put("operation.typeVersion", operation.OperationTypeVersion);
            Put("operation.state", operation.State);
            Put("operation.priority", operation.Priority);
            Put("operation.coordinatorUserId", operation.CoordinatorUserId);
        }

        void PutWorkItem(string? workItemId)
        {
            if (string.IsNullOrWhiteSpace(workItemId))
            {
                return;
            }

            var workItem = GetWorkItem(organizationId, workItemId);
            if (workItem is null)
            {
                return;
            }

            Put("work_item.id", workItem.WorkItemId);
            Put("work_item.kind", workItem.Kind);
            Put("work_item.status", workItem.Status);
            Put("work_item.priority", workItem.Priority);
            Put("work_item.operationId", workItem.OperationId);
            Put("work_item.queueId", workItem.QueueId);
            Put("work_item.assigneeType", workItem.AssigneeType);
            Put("work_item.assigneeId", workItem.AssigneeId);
            Put("work_item.dueAt", workItem.DueAt?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("work_item.version", workItem.Version);
            PutOperation(workItem.OperationId);
        }

        void PutCommitment(string? operationId, string? commitmentId)
        {
            if (string.IsNullOrWhiteSpace(operationId)
                || string.IsNullOrWhiteSpace(commitmentId))
            {
                return;
            }

            var commitment = GetCommitment(organizationId, operationId, commitmentId);
            if (commitment is null)
            {
                return;
            }

            Put("commitment.id", commitment.CommitmentId);
            Put("commitment.kind", commitment.Kind);
            Put("commitment.state", commitment.State);
            Put("commitment.operationId", commitment.OperationId);
            Put("commitment.dueAt", commitment.DueAt?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("commitment.serviceWindowStart", commitment.ServiceWindowStart?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("commitment.serviceWindowEnd", commitment.ServiceWindowEnd?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("commitment.timeZone", commitment.TimeZone);
            Put("commitment.responsiblePartyId", commitment.ResponsiblePartyId);
            PutOperation(commitment.OperationId);
        }

        void PutDecision(string? workItemId, string? decisionId)
        {
            if (string.IsNullOrWhiteSpace(workItemId)
                || string.IsNullOrWhiteSpace(decisionId))
            {
                return;
            }

            var decision = GetWorkItemDecision(organizationId, workItemId, decisionId);
            if (decision is null)
            {
                return;
            }

            Put("decision.id", decision.DecisionId);
            Put("decision.workItemId", decision.WorkItemId);
            Put("decision.status", decision.Status);
            Put("decision.outcome", decision.Outcome);
            PutWorkItem(decision.WorkItemId);
        }

        void PutRecord(string? operationId, string? recordId)
        {
            if (string.IsNullOrWhiteSpace(operationId)
                || string.IsNullOrWhiteSpace(recordId))
            {
                return;
            }

            var snapshot = GetRecord(organizationId, operationId, recordId);
            if (snapshot is null)
            {
                return;
            }

            var record = snapshot.Record;
            Put("record.id", record.RecordId);
            Put("record.recordTypeKey", record.RecordTypeKey);
            Put("record.typeVersion", record.RecordTypeVersion);
            Put("record.state", record.State);
            Put("record.ownerUserId", record.OwnerUserId);
            PutOperation(operationId);
            try
            {
                using var document = JsonDocument.Parse(record.FieldsJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    {
                        state[$"record.fields.{property.Name}"] = property.Value.Clone();
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        string? PayloadString(string key)
        {
            if (sample.Payload is not { } payload
                || payload.ValueKind != JsonValueKind.Object
                || !payload.TryGetProperty(key, out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return value.GetString();
        }

        var payloadOperationId = PayloadString("operationId");
        switch (sample.SubjectType)
        {
            case "operation":
                PutOperation(sample.SubjectId);
                break;
            case "work_item":
                PutWorkItem(sample.SubjectId);
                break;
            case "commitment":
                PutCommitment(payloadOperationId, sample.SubjectId);
                break;
            case "record":
                PutRecord(payloadOperationId, sample.SubjectId);
                break;
            case "decision":
                PutDecision(PayloadString("workItemId"), sample.SubjectId);
                break;
        }

        PutOperation(payloadOperationId);
        PutWorkItem(PayloadString("workItemId"));
        PutDecision(PayloadString("workItemId"), PayloadString("decisionId"));
        PutCommitment(payloadOperationId, PayloadString("commitmentId"));
        PutRecord(payloadOperationId, PayloadString("recordId"));
        return state;
    }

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

    private static void InsertRuleRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        string? ownerUserId,
        string name,
        string? description,
        string status,
        int currentVersion,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rules (
                rule_id, organization_id, owner_user_id, name, description,
                status, current_version, created_at, updated_at)
            VALUES (
                $rule, $organization, $owner, $name, $description,
                $status, $version, $now, $now);
            """;
        Add(command, "$rule", ruleId);
        Add(command, "$organization", organizationId);
        Add(command, "$owner", ownerUserId);
        Add(command, "$name", name);
        Add(command, "$description", description);
        Add(command, "$status", status);
        Add(command, "$version", currentVersion);
        Add(command, "$now", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static void InsertRuleVersionRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        int version,
        string name,
        string? description,
        RuleDraft normalized,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rule_versions (
                organization_id, rule_id, version, name, description,
                trigger_json, conditions_json, actions_json,
                automation_identity_id, catalogue_version, created_at)
            VALUES (
                $organization, $rule, $version, $name, $description,
                $trigger, $conditions, $actions, $identity, $catalogue, $now);
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", version);
        Add(command, "$name", name);
        Add(command, "$description", description);
        Add(command, "$trigger", JsonSerializer.Serialize(
            normalized.Trigger, OperationsJson.Options));
        Add(command, "$conditions", JsonSerializer.Serialize(
            normalized.Conditions ?? [], OperationsJson.Options));
        Add(command, "$actions", JsonSerializer.Serialize(
            normalized.Actions ?? [], OperationsJson.Options));
        Add(command, "$identity", normalized.AutomationIdentityId);
        Add(command, "$catalogue", normalized.CatalogueVersion);
        Add(command, "$now", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static void InsertTriggerRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string triggerId,
        string organizationId,
        string ruleId,
        int ruleVersion,
        string kind,
        bool enabled,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO triggers (
                trigger_id, organization_id, rule_id, rule_version, kind,
                enabled, status, created_at, updated_at)
            VALUES (
                $trigger, $organization, $rule, $version, $kind,
                $enabled, $status, $now, $now);
            """;
        Add(command, "$trigger", triggerId);
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", ruleVersion);
        Add(command, "$kind", kind);
        Add(command, "$enabled", enabled ? 1 : 0);
        Add(command, "$status", enabled ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled);
        Add(command, "$now", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static RuleRecord? ReadRule(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleId,
        int? version)
    {
        var rule = ReadRuleRow(connection, transaction, organizationId, ruleId);
        if (rule is null)
        {
            return null;
        }

        var selectedVersion = version ?? rule.Value.CurrentVersion;
        RuleVersionData? versionRow = null;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT version, name, description, trigger_json,
                       conditions_json, actions_json, automation_identity_id,
                       catalogue_version, created_at
                FROM rule_versions
                WHERE organization_id = $organization AND rule_id = $rule
                  AND version = $version;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$rule", ruleId);
            Add(command, "$version", selectedVersion);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                versionRow = new RuleVersionData(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    ParseTimestamp(reader.GetString(8)));
            }
        }

        if (versionRow is null)
        {
            return null;
        }

        var trigger = ReadTriggerRow(
            connection, transaction, organizationId, ruleId, selectedVersion, versionRow.Value);
        if (trigger is null)
        {
            return null;
        }

        var triggerDefinition = ParseTrigger(versionRow.Value.TriggerJson);
        var conditions = ParseConditions(versionRow.Value.ConditionsJson);
        var actions = ParseActions(versionRow.Value.ActionsJson);
        return new RuleRecord(
            rule.Value.RuleId,
            organizationId,
            rule.Value.OwnerUserId,
            versionRow.Value.Name,
            versionRow.Value.Description,
            rule.Value.Status,
            rule.Value.CurrentVersion,
            versionRow.Value.Version,
            trigger with { Definition = triggerDefinition },
            conditions,
            actions,
            versionRow.Value.AutomationIdentityId,
            versionRow.Value.CatalogueVersion,
            versionRow.Value.CreatedAt,
            rule.Value.CreatedAt,
            rule.Value.UpdatedAt);
    }

    private static RuleRowData? ReadRuleRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rule_id, owner_user_id, name, description, status,
                   current_version, created_at, updated_at
            FROM rules
            WHERE organization_id = $organization AND rule_id = $rule;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new RuleRowData(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(5),
                ParseTimestamp(reader.GetString(6)),
                ParseTimestamp(reader.GetString(7)))
            : null;
    }

    private static RuleTriggerRecord? ReadTriggerRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleId,
        int ruleVersion,
        RuleVersionData versionData)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {TriggerColumns}
            FROM triggers t
            WHERE t.organization_id = $organization AND t.rule_id = $rule
              AND t.rule_version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", ruleVersion);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? ReadTriggerRecord(reader, ParseTrigger(versionData.TriggerJson))
            : null;
    }

    private static RuleTriggerRecord ReadTriggerRecord(SqliteDataReader reader) =>
        ReadTriggerRecord(reader, ParseTrigger(reader.GetString(28)));

    private static RuleTriggerRecord ReadTriggerRecord(
        SqliteDataReader reader,
        RuleTriggerDefinition definition) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetInt64(5) != 0,
            definition,
            ParseTimestamp(reader.GetString(6)),
            ParseTimestamp(reader.GetString(7)),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
            reader.GetString(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.GetInt32(14),
            reader.GetInt32(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            reader.IsDBNull(19) ? null : ParseTimestamp(reader.GetString(19)),
            reader.IsDBNull(20) ? null : ParseTimestamp(reader.GetString(20)),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : ParseTimestamp(reader.GetString(22)),
            reader.IsDBNull(23) ? null : ParseTimestamp(reader.GetString(23)),
            reader.GetInt32(24),
            reader.IsDBNull(25) ? null : ParseTimestamp(reader.GetString(25)),
            reader.IsDBNull(26) ? null : ParseTimestamp(reader.GetString(26)),
            reader.GetInt32(27));

    private static RuleTriggerDefinition ParseTrigger(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RuleTriggerDefinition>(
                    json, RuleJson.Options)
                ?? throw new OperationsValidationException(
                    "Stored rule trigger definition is invalid.");
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule trigger definition is invalid: " + exception.Message);
        }
    }

    private static IReadOnlyList<RuleConditionDefinition> ParseConditions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleConditionDefinition>>(
                    json, RuleJson.Options)
                ?? [];
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule conditions are invalid: " + exception.Message);
        }
    }

    private static IReadOnlyList<RuleActionDefinition> ParseActions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleActionDefinition>>(
                    json, RuleJson.Options)
                ?? [];
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule actions are invalid: " + exception.Message);
        }
    }

    private static Func<string, RuleRecordFieldMetadata?> LoadRecordFieldLookup(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId)
    {
        var schemas = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT schema_json FROM record_type_versions
                WHERE organization_id = $organization
                  AND state IN ('published', 'disabled');
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                schemas.Add(reader.GetString(0));
            }
        }

        var fields = new Dictionary<string, RuleRecordFieldMetadata>(StringComparer.Ordinal);
        foreach (var schemaJson in schemas)
        {
            RecordTypeDefinitionSchema? schema;
            try
            {
                schema = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
                    schemaJson, OperationsJson.Options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (schema is null)
            {
                continue;
            }

            foreach (var field in schema.Fields)
            {
                var sensitive = string.Equals(
                        field.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        field.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase);
                if (!fields.TryGetValue(field.Name, out var existing))
                {
                    fields[field.Name] = new RuleRecordFieldMetadata(
                        field.Name,
                        sensitive ? (field.Sensitivity ?? "personal") : null,
                        field.Type,
                        field.EnumValues);
                }
                else if (sensitive
                    && !string.Equals(existing.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(existing.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase))
                {
                    fields[field.Name] = new RuleRecordFieldMetadata(
                        field.Name, field.Sensitivity ?? "personal", field.Type,
                        field.EnumValues);
                }
            }
        }

        return fieldName => fields.TryGetValue(fieldName, out var metadata)
            ? metadata
            : null;
    }

    private static void EnsureUpdatedAt(
        DateTimeOffset current,
        DateTimeOffset? expectedUpdatedAt)
    {
        if (expectedUpdatedAt is not null && expectedUpdatedAt.Value != current)
        {
            throw new OperationsPreconditionFailedException(
                "The rule changed since it was read.");
        }
    }

    private readonly record struct RuleRowData(
        string RuleId,
        string? OwnerUserId,
        string Name,
        string? Description,
        string Status,
        int CurrentVersion,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);

    private readonly record struct RuleVersionData(
        int Version,
        string Name,
        string? Description,
        string TriggerJson,
        string ConditionsJson,
        string ActionsJson,
        string AutomationIdentityId,
        string CatalogueVersion,
        DateTimeOffset CreatedAt);
}
