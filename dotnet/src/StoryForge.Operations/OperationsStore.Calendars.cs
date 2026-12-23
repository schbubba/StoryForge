using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string CalendarRowColumns = """
        calendar_id, organization_id, name, description, time_zone,
        weekly_windows_json, date_overrides_json, dated_exceptions_json,
        closures_json, version, created_at, updated_at
        """;

    public OrganizationTimeZoneRecord GetOrganizationTimeZone(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            return ReadOrganizationTimeZone(connection, null, organizationId)
                ?? new OrganizationTimeZoneRecord(
                    organizationId, OperationsTimeZones.Default, null, null);
        }
    }

    public OrganizationTimeZoneChangeResult SetOrganizationTimeZone(
        string organizationId,
        string? timeZone,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(actor);
        var cleanZone = OperationsTimeZones.RequireIana(timeZone);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var previous = ReadOrganizationTimeZone(connection, transaction, organizationId)
                ?? new OrganizationTimeZoneRecord(
                    organizationId, OperationsTimeZones.Default, null, null);
            if (string.Equals(previous.TimeZone, cleanZone, StringComparison.Ordinal))
            {
                transaction.Commit();
                return new OrganizationTimeZoneChangeResult(previous, previous, false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO organization_time_zones (
                        organization_id, time_zone, updated_at, updated_by_user_id)
                    VALUES ($organization, $zone, $updated, $actor)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        time_zone = excluded.time_zone,
                        updated_at = excluded.updated_at,
                        updated_by_user_id = excluded.updated_by_user_id;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$zone", cleanZone);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$actor", actor.Id);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            var current = new OrganizationTimeZoneRecord(
                organizationId, cleanZone, now.ToUniversalTime(), actor.Id);
            return new OrganizationTimeZoneChangeResult(previous, current, true);
        }
    }

    public void RestoreOrganizationTimeZone(
        string organizationId,
        OrganizationTimeZoneRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (previous.UpdatedAt is null)
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM organization_time_zones
                    WHERE organization_id = $organization;
                    """;
                Add(delete, "$organization", organizationId);
                delete.ExecuteNonQuery();
            }
            else
            {
                using var upsert = connection.CreateCommand();
                upsert.Transaction = transaction;
                upsert.CommandText = """
                    INSERT INTO organization_time_zones (
                        organization_id, time_zone, updated_at, updated_by_user_id)
                    VALUES ($organization, $zone, $updated, $actor)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        time_zone = excluded.time_zone,
                        updated_at = excluded.updated_at,
                        updated_by_user_id = excluded.updated_by_user_id;
                    """;
                Add(upsert, "$organization", organizationId);
                Add(upsert, "$zone", previous.TimeZone);
                Add(upsert, "$updated", Timestamp(previous.UpdatedAt.Value));
                Add(upsert, "$actor", previous.UpdatedByUserId);
                upsert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public IReadOnlyList<OperationsCalendarRecord> ListCalendars(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {CalendarRowColumns}
                FROM calendars
                WHERE organization_id = $organization
                ORDER BY name COLLATE NOCASE, calendar_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<OperationsCalendarRecord>();
            while (reader.Read())
            {
                rows.Add(ReadCalendar(reader));
            }

            return rows;
        }
    }

    public OperationsCalendarRecord? GetCalendar(string organizationId, string calendarId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            return LoadCalendarRow(connection, null, organizationId, calendarId);
        }
    }

    public OperationsCalendarChangeResult CreateCalendar(
        string organizationId,
        OperationsCalendarWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var name = OperationsCalendarValidation.RequireName(input.Name);
        var description = OperationsCalendarValidation.NormalizeDescription(input.Description);
        var timeZone = OperationsTimeZones.RequireIana(input.TimeZone);
        var weekly = OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
        var overrides = OperationsCalendarValidation.NormalizeDateOverrides(input.DateOverrides);
        var exceptions = OperationsCalendarValidation.NormalizeDatedExceptions(input.DatedExceptions);
        var closures = OperationsCalendarValidation.NormalizeClosures(input.Closures);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var calendarId = OperationsIds.NewCalendar();
            var record = new OperationsCalendarRecord(
                calendarId,
                organizationId,
                name,
                description,
                timeZone,
                weekly,
                overrides,
                exceptions,
                closures,
                1,
                now.ToUniversalTime(),
                now.ToUniversalTime());
            InsertCalendarRow(connection, transaction, record);
            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "calendar",
                calendarId,
                "calendar.changed",
                actor,
                "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "created",
                    ["timeZone"] = timeZone,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                null, record, ["name", "timeZone", "weeklyWindows"], true);
        }
    }

    public OperationsCalendarChangeResult? UpdateCalendar(
        string organizationId,
        string calendarId,
        OperationsCalendarWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadCalendarRow(connection, transaction, organizationId, calendarId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var name = input.Name is null
                ? current.Name
                : OperationsCalendarValidation.RequireName(input.Name);
            var description = input.DescriptionSpecified
                ? OperationsCalendarValidation.NormalizeDescription(input.Description)
                : current.Description;
            var timeZone = input.TimeZone is null
                ? current.TimeZone
                : OperationsTimeZones.RequireIana(input.TimeZone);
            var weekly = input.WeeklyWindows is null
                ? current.WeeklyWindows
                : OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            var overrides = input.DateOverrides is null
                ? current.DateOverrides
                : OperationsCalendarValidation.NormalizeDateOverrides(input.DateOverrides);
            var exceptions = input.DatedExceptions is null
                ? current.DatedExceptions
                : OperationsCalendarValidation.NormalizeDatedExceptions(input.DatedExceptions);
            var closures = input.Closures is null
                ? current.Closures
                : OperationsCalendarValidation.NormalizeClosures(input.Closures);
            var changedFields = new List<string>();
            if (!string.Equals(current.Name, name, StringComparison.Ordinal))
            {
                changedFields.Add("name");
            }

            if (!string.Equals(current.Description, description, StringComparison.Ordinal))
            {
                changedFields.Add("description");
            }

            if (!string.Equals(current.TimeZone, timeZone, StringComparison.Ordinal))
            {
                changedFields.Add("timeZone");
            }

            if (!JsonEquals(current.WeeklyWindows, weekly))
            {
                changedFields.Add("weeklyWindows");
            }

            if (!JsonEquals(current.DateOverrides, overrides))
            {
                changedFields.Add("dateOverrides");
            }

            if (!JsonEquals(current.DatedExceptions, exceptions))
            {
                changedFields.Add("datedExceptions");
            }

            if (!JsonEquals(current.Closures, closures))
            {
                changedFields.Add("closures");
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new OperationsCalendarChangeResult(
                    current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                TimeZone = timeZone,
                WeeklyWindows = weekly,
                DateOverrides = overrides,
                DatedExceptions = exceptions,
                Closures = closures,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE calendars
                    SET name = $name, description = $description,
                        time_zone = $zone,
                        weekly_windows_json = $weekly,
                        date_overrides_json = $overrides,
                        dated_exceptions_json = $exceptions,
                        closures_json = $closures,
                        version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND calendar_id = $calendar;
                    """;
                Add(command, "$name", updated.Name);
                Add(command, "$description", updated.Description);
                Add(command, "$zone", updated.TimeZone);
                Add(command, "$weekly", JsonSerializer.Serialize(
                    updated.WeeklyWindows, OperationsJson.Options));
                Add(command, "$overrides", JsonSerializer.Serialize(
                    updated.DateOverrides, OperationsJson.Options));
                Add(command, "$exceptions", JsonSerializer.Serialize(
                    updated.DatedExceptions, OperationsJson.Options));
                Add(command, "$closures", JsonSerializer.Serialize(
                    updated.Closures, OperationsJson.Options));
                Add(command, "$version", updated.Version);
                Add(command, "$updated", Timestamp(updated.UpdatedAt));
                Add(command, "$organization", organizationId);
                Add(command, "$calendar", calendarId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "calendar",
                calendarId,
                "calendar.changed",
                actor,
                "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "updated",
                    ["changedFields"] = changedFields,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                current, updated, changedFields, true);
        }
    }

    public OperationsCalendarChangeResult? DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadCalendarRow(connection, transaction, organizationId, calendarId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (ResourceReferencesCalendar(connection, transaction, organizationId, calendarId))
            {
                throw new OperationsConflictException(
                    "The calendar is in use by a resource and cannot be deleted.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM calendars
                    WHERE organization_id = $organization AND calendar_id = $calendar;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$calendar", calendarId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "calendar",
                calendarId,
                "calendar.changed",
                actor,
                "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "deleted",
                    ["timeZone"] = current.TimeZone,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                current, null, ["deleted"], true);
        }
    }

    public void RestoreCalendar(
        string organizationId,
        OperationsCalendarRecord record)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            InsertCalendarRow(connection, transaction, record with
            {
                OrganizationId = organizationId,
            });
            transaction.Commit();
        }
    }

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

    public BottleneckViewRecord GetBottleneckView(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            var queues = new List<(string QueueId, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT queue_id, name
                    FROM queues
                    WHERE organization_id = $organization AND status = 'active'
                    ORDER BY name COLLATE NOCASE, queue_id;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    queues.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            var openByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var overdueByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var oldestByQueue = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            var openTotal = 0;
            var overdueTotal = 0;
            var upcomingTotal = 0;
            DateTimeOffset? oldestOverall = null;
            var upcomingEnd = instant.AddHours(24);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT queue_id, due_at, created_at
                    FROM work_items
                    WHERE organization_id = $organization
                      AND status NOT IN ('done', 'cancelled')
                    ORDER BY work_item_id;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var queueId = reader.IsDBNull(0) ? null : reader.GetString(0);
                    var dueAt = reader.IsDBNull(1) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(1));
                    var createdAt = ParseTimestamp(reader.GetString(2));
                    openTotal++;
                    if (queueId is not null)
                    {
                        openByQueue[queueId] = openByQueue.GetValueOrDefault(queueId) + 1;
                    }

                    if (dueAt is not null && dueAt.Value < instant)
                    {
                        overdueTotal++;
                        if (queueId is not null)
                        {
                            overdueByQueue[queueId] = overdueByQueue.GetValueOrDefault(queueId) + 1;
                        }
                    }
                    else if (dueAt is not null && dueAt.Value >= instant && dueAt.Value < upcomingEnd)
                    {
                        upcomingTotal++;
                    }

                    if (queueId is not null)
                    {
                        if (!oldestByQueue.TryGetValue(queueId, out var oldest)
                            || createdAt < oldest)
                        {
                            oldestByQueue[queueId] = createdAt;
                        }
                    }

                    if (oldestOverall is null || createdAt < oldestOverall.Value)
                    {
                        oldestOverall = createdAt;
                    }
                }
            }

            var waitingByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var openDecisions = 0;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT w.queue_id, COUNT(*)
                    FROM work_item_decisions AS d
                    JOIN work_items AS w
                      ON w.organization_id = d.organization_id
                     AND w.work_item_id = d.work_item_id
                    WHERE d.organization_id = $organization AND d.status = 'open'
                    GROUP BY w.queue_id;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var count = reader.GetInt32(1);
                    openDecisions += count;
                    if (!reader.IsDBNull(0))
                    {
                        waitingByQueue[reader.GetString(0)] = count;
                    }
                }
            }

            var overdueCommitments = 0;
            var calendars = LoadAllCalendars(connection, null, organizationId);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"""
                    SELECT {CommitmentRowColumns}
                    FROM commitments
                    WHERE organization_id = $organization
                      AND state NOT IN ('fulfilled', 'cancelled');
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var commitment = ReadCommitment(reader);
                    var calendar = CalendarFor(calendars, commitment);
                    var (_, breachAt) = CommitmentRiskInstants(commitment, calendar);
                    if (breachAt is not null && breachAt.Value < instant)
                    {
                        overdueCommitments++;
                    }
                }
            }

            var queueRows = queues.Select(queue =>
            {
                oldestByQueue.TryGetValue(queue.QueueId, out var oldest);
                var hasOldest = oldestByQueue.ContainsKey(queue.QueueId);
                return new QueueBottleneckRecord(
                    queue.QueueId,
                    queue.Name,
                    openByQueue.GetValueOrDefault(queue.QueueId),
                    overdueByQueue.GetValueOrDefault(queue.QueueId),
                    waitingByQueue.GetValueOrDefault(queue.QueueId),
                    hasOldest ? AgeSeconds(instant, oldest) : 0,
                    hasOldest ? oldest : null);
            }).ToArray();

            return new BottleneckViewRecord(
                instant,
                ReadOrganizationTimeZone(connection, null, organizationId)?.TimeZone
                    ?? OperationsTimeZones.Default,
                upcomingEnd,
                oldestOverall is null ? 0 : AgeSeconds(instant, oldestOverall.Value),
                oldestOverall,
                openTotal,
                overdueTotal,
                upcomingTotal,
                overdueCommitments,
                openDecisions,
                queueRows);
        }
    }

    internal static OperationsCalendarRecord? LoadCalendarRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string calendarId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CalendarRowColumns}
            FROM calendars
            WHERE organization_id = $organization AND calendar_id = $calendar;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$calendar", calendarId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCalendar(reader) : null;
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

    private static long AgeSeconds(DateTimeOffset asOf, DateTimeOffset created) =>
        Math.Max(0L, (long)(asOf - created).TotalSeconds);

    private static OrganizationTimeZoneRecord? ReadOrganizationTimeZone(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, time_zone, updated_at, updated_by_user_id
            FROM organization_time_zones
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new OrganizationTimeZoneRecord(
                reader.GetString(0),
                reader.GetString(1),
                ParseTimestamp(reader.GetString(2)),
                reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    private static OperationsCalendarRecord ReadCalendar(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            ReadCalendarJson<OperationsCalendarWeeklyWindow>(reader.GetString(5)),
            ReadCalendarJson<OperationsCalendarDateOverride>(reader.GetString(6)),
            ReadCalendarJson<OperationsCalendarDatedException>(reader.GetString(7)),
            ReadCalendarJson<OperationsCalendarClosure>(reader.GetString(8)),
            reader.GetInt32(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)));

    private static IReadOnlyList<T> ReadCalendarJson<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T[]>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void RemoveCalendarForRollback(string organizationId, string calendarId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM calendars
                WHERE organization_id = $organization AND calendar_id = $calendar;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$calendar", calendarId);
            command.ExecuteNonQuery();
        }
    }

    private static void InsertCalendarRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OperationsCalendarRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO calendars (
                calendar_id, organization_id, name, description, time_zone,
                weekly_windows_json, date_overrides_json, dated_exceptions_json,
                closures_json, version, created_at, updated_at)
            VALUES (
                $calendar, $organization, $name, $description, $zone,
                $weekly, $overrides, $exceptions, $closures, $version,
                $created, $updated)
            ON CONFLICT(calendar_id) DO UPDATE SET
                organization_id = excluded.organization_id,
                name = excluded.name,
                description = excluded.description,
                time_zone = excluded.time_zone,
                weekly_windows_json = excluded.weekly_windows_json,
                date_overrides_json = excluded.date_overrides_json,
                dated_exceptions_json = excluded.dated_exceptions_json,
                closures_json = excluded.closures_json,
                version = excluded.version,
                created_at = excluded.created_at,
                updated_at = excluded.updated_at;
            """;
        Add(command, "$calendar", record.CalendarId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$name", record.Name);
        Add(command, "$description", record.Description);
        Add(command, "$zone", record.TimeZone);
        Add(command, "$weekly", JsonSerializer.Serialize(record.WeeklyWindows, OperationsJson.Options));
        Add(command, "$overrides", JsonSerializer.Serialize(record.DateOverrides, OperationsJson.Options));
        Add(command, "$exceptions", JsonSerializer.Serialize(record.DatedExceptions, OperationsJson.Options));
        Add(command, "$closures", JsonSerializer.Serialize(record.Closures, OperationsJson.Options));
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static bool JsonEquals<T>(T left, T right) =>
        string.Equals(
            JsonSerializer.Serialize(left, OperationsJson.Options),
            JsonSerializer.Serialize(right, OperationsJson.Options),
            StringComparison.Ordinal);

    private static Dictionary<string, OperationsCalendarRecord> LoadAllCalendars(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CalendarRowColumns}
            FROM calendars
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, OperationsCalendarRecord>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var record = ReadCalendar(reader);
            result[record.CalendarId] = record;
        }

        return result;
    }

    private static Dictionary<string, CommitmentRiskPolicyRecord> LoadRiskPolicies(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, operation_type_key, at_risk_lead_seconds,
                   require_incomplete_work, updated_at
            FROM commitment_risk_policies
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, CommitmentRiskPolicyRecord>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var storedKey = reader.GetString(1);
            var record = new CommitmentRiskPolicyRecord(
                reader.GetString(0),
                storedKey == "*" ? null : storedKey,
                reader.GetInt32(2),
                reader.GetInt32(3) == 1,
                ParseTimestamp(reader.GetString(4)));
            result[storedKey] = record;
        }

        return result;
    }

    private static CommitmentRiskPolicyRecord? ReadRiskPolicyRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string storedKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, operation_type_key, at_risk_lead_seconds,
                   require_incomplete_work, updated_at
            FROM commitment_risk_policies
            WHERE organization_id = $organization AND operation_type_key = $typeKey;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", storedKey);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new CommitmentRiskPolicyRecord(
                reader.GetString(0),
                storedKey == "*" ? null : reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3) == 1,
                ParseTimestamp(reader.GetString(4)))
            : null;
    }

    private static CommitmentRiskPolicyRecord EffectivePolicy(
        IReadOnlyDictionary<string, CommitmentRiskPolicyRecord> policies,
        string organizationId,
        string? operationTypeKey)
    {
        if (operationTypeKey is not null
            && policies.TryGetValue(operationTypeKey, out var specific))
        {
            return specific;
        }

        return policies.TryGetValue("*", out var fallback)
            ? fallback
            : new CommitmentRiskPolicyRecord(
                organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
    }

    private static bool OperationTypeExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string operationTypeKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM operation_type_versions
            WHERE organization_id = $organization AND type_key = $typeKey
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", operationTypeKey);
        return command.ExecuteScalar() is not null;
    }

    private static Dictionary<string, string> LoadOperationTypeKeys(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id, operation_type_key
            FROM operations
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }
}
