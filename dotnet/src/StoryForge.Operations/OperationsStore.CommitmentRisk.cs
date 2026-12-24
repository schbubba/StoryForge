using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{

    public IReadOnlyList<CommitmentRiskPolicyRecord> ListCommitmentRiskPolicies(
        string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            var policies = LoadRiskPolicies(connection, null, organizationId);
            return policies.Values.OrderBy(item => item.OperationTypeKey ?? string.Empty).ToArray();
        }
    }

    public OperationsRiskPolicyViewRecord GetRiskPolicyView(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            var policies = LoadRiskPolicies(connection, null, organizationId);
            var defaultPolicy = policies.TryGetValue("*", out var value)
                ? value
                : new CommitmentRiskPolicyRecord(
                    organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
            var overrides = policies.Values
                .Where(item => item.OperationTypeKey is not null)
                .OrderBy(item => item.OperationTypeKey, StringComparer.Ordinal)
                .ToArray();
            return new OperationsRiskPolicyViewRecord(defaultPolicy, overrides);
        }
    }

    public CommitmentRiskPolicyChangeResult UpsertCommitmentRiskPolicy(
        string organizationId,
        string? operationTypeKey,
        int atRiskLeadSeconds,
        bool requireIncompleteWork,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(actor);
        var cleanTypeKey = string.IsNullOrWhiteSpace(operationTypeKey)
            ? null
            : operationTypeKey.Trim();
        if (cleanTypeKey is not null && !OperationsDefinitionValidator.IsSafeToken(cleanTypeKey, 64))
        {
            throw new OperationsValidationException(
                "operationTypeKey must be a safe identifier.");
        }

        if (atRiskLeadSeconds is < 0 or > 2_592_000)
        {
            throw new OperationsValidationException(
                "atRiskLeadSeconds must be between 0 and 2592000.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (cleanTypeKey is not null && !OperationTypeExists(
                    connection, transaction, organizationId, cleanTypeKey))
            {
                throw new OperationsValidationException(
                    $"operationTypeKey '{cleanTypeKey}' was not found in the organization.");
            }

            var storedKey = cleanTypeKey ?? "*";
            var previous = ReadRiskPolicyRow(connection, transaction, organizationId, storedKey);
            var current = new CommitmentRiskPolicyRecord(
                organizationId,
                cleanTypeKey,
                atRiskLeadSeconds,
                requireIncompleteWork,
                now.ToUniversalTime());
            if (previous is not null
                && previous.AtRiskLeadSeconds == atRiskLeadSeconds
                && previous.RequireIncompleteWork == requireIncompleteWork)
            {
                transaction.Commit();
                return new CommitmentRiskPolicyChangeResult(previous, previous, [], false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO commitment_risk_policies (
                        organization_id, operation_type_key, at_risk_lead_seconds,
                        require_incomplete_work, updated_at)
                    VALUES ($organization, $typeKey, $lead, $requireWork, $updated)
                    ON CONFLICT(organization_id, operation_type_key) DO UPDATE SET
                        at_risk_lead_seconds = excluded.at_risk_lead_seconds,
                        require_incomplete_work = excluded.require_incomplete_work,
                        updated_at = excluded.updated_at;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$typeKey", storedKey);
                Add(command, "$lead", atRiskLeadSeconds);
                Add(command, "$requireWork", requireIncompleteWork ? 1 : 0);
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            var changed = new List<string>();
            if (previous is null || previous.AtRiskLeadSeconds != atRiskLeadSeconds)
            {
                changed.Add("atRiskLeadSeconds");
            }

            if (previous is null || previous.RequireIncompleteWork != requireIncompleteWork)
            {
                changed.Add("requireIncompleteWork");
            }

            return new CommitmentRiskPolicyChangeResult(previous, current, changed, true);
        }
    }

    public void RestoreCommitmentRiskPolicy(
        string organizationId,
        string? operationTypeKey,
        CommitmentRiskPolicyRecord? previous)
    {
        RequireOrganization(organizationId);
        var storedKey = string.IsNullOrWhiteSpace(operationTypeKey)
            ? "*"
            : operationTypeKey.Trim();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (previous is null)
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM commitment_risk_policies
                    WHERE organization_id = $organization AND operation_type_key = $typeKey;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$typeKey", storedKey);
                delete.ExecuteNonQuery();
            }
            else
            {
                using var upsert = connection.CreateCommand();
                upsert.Transaction = transaction;
                upsert.CommandText = """
                    INSERT INTO commitment_risk_policies (
                        organization_id, operation_type_key, at_risk_lead_seconds,
                        require_incomplete_work, updated_at)
                    VALUES ($organization, $typeKey, $lead, $requireWork, $updated)
                    ON CONFLICT(organization_id, operation_type_key) DO UPDATE SET
                        at_risk_lead_seconds = excluded.at_risk_lead_seconds,
                        require_incomplete_work = excluded.require_incomplete_work,
                        updated_at = excluded.updated_at;
                    """;
                Add(upsert, "$organization", organizationId);
                Add(upsert, "$typeKey", storedKey);
                Add(upsert, "$lead", previous.AtRiskLeadSeconds);
                Add(upsert, "$requireWork", previous.RequireIncompleteWork ? 1 : 0);
                Add(upsert, "$updated", Timestamp(previous.UpdatedAt));
                upsert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    /// <summary>
    /// Derives at-risk events and permanent breach facts for every organization
    /// from current commitments, calendars, policies and work state. Repeated
    /// calls are replay safe through unique event and breach keys.
    /// </summary>
    public CommitmentRiskEvaluationResult EvaluateCommitmentRisk(DateTimeOffset now)
    {
        var evaluatedAt = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var rows = new List<(CommitmentRecord Commitment, string OperationTypeKey)>();
            using (var query = connection.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = """
                    SELECT c.*, o.operation_type_key
                    FROM commitments AS c
                    JOIN operations AS o
                      ON o.organization_id = c.organization_id
                     AND o.operation_id = c.operation_id
                    WHERE c.state NOT IN ('fulfilled', 'cancelled', 'breached')
                    ORDER BY c.organization_id, c.commitment_id;
                    """;
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add((ReadCommitment(reader), reader.GetString(20)));
                }
            }

            var organizations = rows
                .Select(item => item.Commitment.OrganizationId)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var calendarsByOrg = new Dictionary<string, Dictionary<string, OperationsCalendarRecord>>(
                StringComparer.Ordinal);
            var policiesByOrg = new Dictionary<string, Dictionary<string, CommitmentRiskPolicyRecord>>(
                StringComparer.Ordinal);
            foreach (var organizationId in organizations)
            {
                calendarsByOrg[organizationId] = LoadAllCalendars(
                    connection, transaction, organizationId);
                policiesByOrg[organizationId] = LoadRiskPolicies(
                    connection, transaction, organizationId);
            }

            var breachesRecorded = 0;
            var atRiskRecorded = 0;
            foreach (var (commitment, operationTypeKey) in rows)
            {
                var calendars = calendarsByOrg[commitment.OrganizationId];
                OperationsCalendarRecord? calendar = null;
                if (commitment.CalendarId is not null)
                {
                    calendars.TryGetValue(commitment.CalendarId, out calendar);
                }

                var (referenceAt, breachAt) = CommitmentRiskInstants(commitment, calendar);
                if (breachAt is not null && evaluatedAt >= breachAt.Value)
                {
                    var reason = commitment.ServiceWindowEnd is not null
                        ? "service_window_ended"
                        : "deadline_passed";
                    using var insert = connection.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO commitment_breaches (
                            commitment_id, organization_id, operation_id, due_at,
                            breached_at, reason_code, condition_key, created_at)
                        VALUES (
                            $commitment, $organization, $operation, $due,
                            $breached, $reason, $key, $created)
                        ON CONFLICT(commitment_id) DO NOTHING;
                        """;
                    Add(insert, "$commitment", commitment.CommitmentId);
                    Add(insert, "$organization", commitment.OrganizationId);
                    Add(insert, "$operation", commitment.OperationId);
                    Add(insert, "$due", Timestamp(breachAt.Value));
                    Add(insert, "$breached", Timestamp(evaluatedAt));
                    Add(insert, "$reason", reason);
                    Add(insert, "$key", $"commitment.breached:{commitment.CommitmentId}");
                    Add(insert, "$created", Timestamp(evaluatedAt));
                    if (insert.ExecuteNonQuery() == 1)
                    {
                        using (var update = connection.CreateCommand())
                        {
                            update.Transaction = transaction;
                            update.CommandText = """
                                UPDATE commitments
                                SET state = 'breached', updated_at = $updated
                                WHERE organization_id = $organization
                                  AND operation_id = $operation
                                  AND commitment_id = $commitment
                                  AND state NOT IN ('fulfilled', 'cancelled');
                                """;
                            Add(update, "$updated", Timestamp(evaluatedAt));
                            Add(update, "$organization", commitment.OrganizationId);
                            Add(update, "$operation", commitment.OperationId);
                            Add(update, "$commitment", commitment.CommitmentId);
                            update.ExecuteNonQuery();
                        }

                        var breachedCommitment = commitment with
                        {
                            State = CommitmentStates.Breached,
                            UpdatedAt = evaluatedAt,
                        };
                        RecordRiskEventIfNew(
                            connection,
                            transaction,
                            breachedCommitment,
                            "commitment.breached",
                            "breached",
                            reason,
                            breachAt.Value,
                            $"commitment.breached:{commitment.CommitmentId}",
                            evaluatedAt);
                        breachesRecorded++;
                    }

                    continue;
                }

                var policy = EffectivePolicy(
                    policiesByOrg[commitment.OrganizationId],
                    commitment.OrganizationId,
                    operationTypeKey);
                var hasIncompleteWork = policy.RequireIncompleteWork
                    && HasIncompleteWork(
                        connection, transaction,
                        commitment.OrganizationId, commitment.OperationId);
                var atRiskReason = CommitmentAtRiskReason(
                    commitment,
                    calendar,
                    policy,
                    hasIncompleteWork,
                    evaluatedAt,
                    out var riskReference);
                if (atRiskReason is not null && riskReference is not null)
                {
                    var conditionKey =
                        $"commitment.at_risk:{commitment.CommitmentId}:{atRiskReason}:{riskReference.Value.ToUnixTimeSeconds()}";
                    if (RecordRiskEventIfNew(
                            connection,
                            transaction,
                            commitment,
                            "commitment.at_risk",
                            "at_risk",
                            atRiskReason,
                            riskReference.Value,
                            conditionKey,
                            evaluatedAt))
                    {
                        atRiskRecorded++;
                    }
                }
            }

            transaction.Commit();
            return new CommitmentRiskEvaluationResult(
                organizations.Length, breachesRecorded, atRiskRecorded);
        }
    }

    public AtRiskViewRecord GetAtRiskView(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            var calendars = LoadAllCalendars(connection, null, organizationId);
            var policies = LoadRiskPolicies(connection, null, organizationId);
            var operationTypes = LoadOperationTypeKeys(connection, null, organizationId);
            var commitments = new Dictionary<string, CommitmentRecord>(StringComparer.Ordinal);
            using (var query = connection.CreateCommand())
            {
                query.CommandText = $"""
                    SELECT {CommitmentRowColumns}
                    FROM commitments
                    WHERE organization_id = $organization
                    ORDER BY commitment_id;
                    """;
                Add(query, "$organization", organizationId);
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    var record = ReadCommitment(reader);
                    commitments[record.CommitmentId] = record;
                }
            }

            var breached = new Dictionary<string, CommitmentBreachRecord>(StringComparer.Ordinal);
            using (var query = connection.CreateCommand())
            {
                query.CommandText = """
                    SELECT commitment_id, organization_id, operation_id, due_at,
                           breached_at, reason_code, condition_key
                    FROM commitment_breaches
                    WHERE organization_id = $organization;
                    """;
                Add(query, "$organization", organizationId);
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    var breach = new CommitmentBreachRecord(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        ParseTimestamp(reader.GetString(3)),
                        ParseTimestamp(reader.GetString(4)),
                        reader.GetString(5),
                        reader.GetString(6));
                    breached[breach.CommitmentId] = breach;
                }
            }

            var items = new List<CommitmentRiskItemRecord>();
            foreach (var breach in breached.Values)
            {
                if (breach.BreachedAt > instant
                    || !commitments.TryGetValue(breach.CommitmentId, out var commitment))
                {
                    continue;
                }

                items.Add(new CommitmentRiskItemRecord(
                    commitment with { BreachedAt = breach.BreachedAt },
                    operationTypes.GetValueOrDefault(commitment.OperationId, string.Empty),
                    "breached",
                    breach.ReasonCode,
                    breach.DueAt,
                    breach.DueAt,
                    breach.DueAt,
                    breach.BreachedAt));
            }

            foreach (var commitment in commitments.Values)
            {
                var hasStoredBreach = breached.TryGetValue(
                    commitment.CommitmentId, out var storedBreach);
                if (hasStoredBreach && storedBreach!.BreachedAt <= instant)
                {
                    continue;
                }

                if (string.Equals(commitment.State, CommitmentStates.Breached, StringComparison.Ordinal))
                {
                    if (!hasStoredBreach)
                    {
                        continue;
                    }
                }
                else if (CommitmentStates.IsTerminal(commitment.State))
                {
                    continue;
                }

                var calendar = CalendarFor(calendars, commitment);
                var (referenceAt, breachAt) = CommitmentRiskInstants(commitment, calendar);
                var operationTypeKey = operationTypes.GetValueOrDefault(
                    commitment.OperationId, string.Empty);
                if (breachAt is not null && instant >= breachAt.Value)
                {
                    items.Add(new CommitmentRiskItemRecord(
                        commitment,
                        operationTypeKey,
                        "breached",
                        commitment.ServiceWindowEnd is not null
                            ? "service_window_ended"
                            : "deadline_passed",
                        EffectiveCommitmentDue(commitment, calendar),
                        referenceAt,
                        breachAt,
                        breachAt));
                    continue;
                }

                var policy = EffectivePolicy(policies, organizationId, operationTypeKey);
                var hasIncompleteWork = policy.RequireIncompleteWork
                    && HasIncompleteWork(
                        connection, null, organizationId, commitment.OperationId);
                var reason = CommitmentAtRiskReason(
                    commitment,
                    calendar,
                    policy,
                    hasIncompleteWork,
                    instant,
                    out var riskReference);
                if (reason is null || riskReference is null)
                {
                    continue;
                }

                items.Add(new CommitmentRiskItemRecord(
                    commitment,
                    operationTypeKey,
                    "at_risk",
                    reason,
                    EffectiveCommitmentDue(commitment, calendar),
                    riskReference,
                    breachAt,
                    null));
            }

            return new AtRiskViewRecord(
                instant,
                ReadOrganizationTimeZone(connection, null, organizationId)?.TimeZone
                    ?? OperationsTimeZones.Default,
                items
                    .OrderBy(item => item.ReferenceAt ?? item.BreachedAt ?? DateTimeOffset.MaxValue)
                    .ThenBy(item => item.Commitment.CommitmentId, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    internal static CommitmentRecord EnrichCommitment(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CommitmentRecord record)
    {
        OperationsCalendarRecord? calendar = null;
        if (record.CalendarId is not null)
        {
            calendar = LoadCalendarRow(
                connection, transaction, record.OrganizationId, record.CalendarId);
        }

        DateTimeOffset? breachedAt = null;
        using (var breach = connection.CreateCommand())
        {
            breach.Transaction = transaction;
            breach.CommandText = """
                SELECT breached_at FROM commitment_breaches
                WHERE organization_id = $organization AND commitment_id = $commitment;
                """;
            Add(breach, "$organization", record.OrganizationId);
            Add(breach, "$commitment", record.CommitmentId);
            var value = breach.ExecuteScalar() as string;
            if (value is not null)
            {
                breachedAt = ParseTimestamp(value);
            }
        }

        return record with
        {
            EffectiveDueAt = EffectiveCommitmentDue(record, calendar),
            BreachedAt = breachedAt,
        };
    }

    internal static DateTimeOffset? EffectiveCommitmentDue(
        CommitmentRecord commitment,
        OperationsCalendarRecord? calendar)
    {
        if (commitment.DeadlineKind is CommitmentDeadlineKinds.BusinessDays
                or CommitmentDeadlineKinds.BusinessHours
            && calendar is not null
            && commitment.DeadlineAmount is > 0
            && commitment.DeadlineAnchorAt is not null)
        {
            try
            {
                return commitment.DeadlineKind == CommitmentDeadlineKinds.BusinessDays
                    ? OperationsCalendarResolver.AddBusinessDays(
                        calendar,
                        commitment.DeadlineAnchorAt.Value,
                        commitment.DeadlineAmount.Value)
                    : OperationsCalendarResolver.AddBusinessHours(
                        calendar,
                        commitment.DeadlineAnchorAt.Value,
                        commitment.DeadlineAmount.Value);
            }
            catch (OperationsValidationException)
            {
                return commitment.DueAt;
            }
        }

        return commitment.DueAt;
    }

    internal static (DateTimeOffset? ReferenceAt, DateTimeOffset? BreachAt)
        CommitmentRiskInstants(
            CommitmentRecord commitment,
            OperationsCalendarRecord? calendar)
    {
        if (commitment.ServiceWindowStart is not null
            && commitment.ServiceWindowEnd is not null)
        {
            return (commitment.ServiceWindowStart, commitment.ServiceWindowEnd);
        }

        var due = EffectiveCommitmentDue(commitment, calendar);
        return (due, due);
    }

    private static string? CommitmentAtRiskReason(
        CommitmentRecord commitment,
        OperationsCalendarRecord? calendar,
        CommitmentRiskPolicyRecord policy,
        bool hasIncompleteWork,
        DateTimeOffset asOf,
        out DateTimeOffset? referenceAt)
    {
        referenceAt = null;
        if (commitment.ServiceWindowStart is not null
            && commitment.ServiceWindowEnd is not null
            && calendar is not null
            && !OperationsCalendarResolver.IsWindowWithinOpenHours(
                calendar,
                commitment.ServiceWindowStart.Value,
                commitment.ServiceWindowEnd.Value))
        {
            referenceAt = commitment.ServiceWindowStart;
            return "calendar_conflict";
        }

        var (riskReference, _) = CommitmentRiskInstants(commitment, calendar);
        if (policy.AtRiskLeadSeconds <= 0
            || riskReference is null
            || riskReference.Value <= asOf
            || riskReference.Value - asOf > TimeSpan.FromSeconds(policy.AtRiskLeadSeconds)
            || (policy.RequireIncompleteWork && !hasIncompleteWork))
        {
            return null;
        }

        referenceAt = riskReference;
        return "deadline_approaching";
    }

    private static bool RecordRiskEventIfNew(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CommitmentRecord commitment,
        string eventType,
        string riskStatus,
        string reasonCode,
        DateTimeOffset referenceAt,
        string conditionKey,
        DateTimeOffset now)
    {
        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = """
                SELECT 1 FROM business_events
                WHERE organization_id = $organization AND event_key = $key
                LIMIT 1;
                """;
            Add(check, "$organization", commitment.OrganizationId);
            Add(check, "$key", conditionKey);
            if (check.ExecuteScalar() is not null)
            {
                return false;
            }
        }

        var metadata = new Dictionary<string, object?>
        {
            ["commitmentId"] = commitment.CommitmentId,
            ["operationId"] = commitment.OperationId,
            ["kind"] = commitment.Kind,
            ["state"] = commitment.State,
            ["riskStatus"] = riskStatus,
            ["reasonCode"] = reasonCode,
            ["referenceAt"] = referenceAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["conditionKey"] = conditionKey,
        };
        InsertTimeline(
            connection,
            transaction,
            commitment.OrganizationId,
            commitment.OperationId,
            "commitment",
            commitment.CommitmentId,
            eventType,
            new OperationsActor("system", null),
            eventType,
            metadata,
            now,
            businessEventKey: conditionKey,
            businessSubjectType: "commitment",
            businessSubjectId: commitment.CommitmentId,
            businessSource: BusinessEventSources.System,
            businessPayload: metadata);
        return true;
    }

    private static bool HasIncompleteWork(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM work_items
            WHERE organization_id = $organization
              AND operation_id = $operation
              AND status NOT IN ('done', 'cancelled')
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$operation", operationId);
        return command.ExecuteScalar() is not null;
    }

    private static OperationsCalendarRecord? CalendarFor(
        IReadOnlyDictionary<string, OperationsCalendarRecord> calendars,
        CommitmentRecord commitment) =>
        commitment.CalendarId is not null
            && calendars.TryGetValue(commitment.CalendarId, out var calendar)
                ? calendar
                : null;
}
