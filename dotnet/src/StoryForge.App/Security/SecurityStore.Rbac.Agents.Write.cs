using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    public AgentRecord CreateAgent(
        string organizationId,
        string name,
        string? description,
        string? instructions,
        IReadOnlyList<string>? roles,
        string? createdByUserId,
        string tokenId,
        string? tokenName,
        string tokenPrefix,
        string tokenHash,
        string[] scopes,
        DateTimeOffset? expiresAt)
    {
        var cleanName = AgentRules.NormalizeName(name);
        var cleanDescription = AgentRules.NormalizeDescription(description);
        var cleanRoles = AgentRules.NormalizeRoles(roles);
        var (normalizedInstructions, instructionsSha256) = AgentInstructions.Normalize(instructions);
        var cleanScopes = AgentTokenRules.Validate(scopes);
        var agentId = $"agent_{Guid.NewGuid():N}";
        var serviceIdentityId = $"svc_{Guid.NewGuid():N}";
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        lock (_gate)
        {
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                if (FindOrganization(connection, organizationId, transaction) is null)
                {
                    throw new KeyNotFoundException(
                        $"Organization '{organizationId}' was not found.");
                }

                using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO service_identities (
                            service_identity_id, organization_id, name, description,
                            status, created_by_user_id, created_at, updated_at)
                        VALUES ($id, $org, $name, $description, 'active', $by, $now, $now);
                        """;
                    Add(insert, "$id", serviceIdentityId);
                    Add(insert, "$org", organizationId);
                    Add(insert, "$name", cleanName);
                    Add(insert, "$description", cleanDescription);
                    Add(insert, "$by", createdByUserId);
                    Add(insert, "$now", now);
                    insert.ExecuteNonQuery();
                }

                foreach (var role in cleanRoles)
                {
                    InsertRoleAssignment(
                        connection,
                        transaction,
                        organizationId,
                        "organization",
                        organizationId,
                        RbacPrincipal.ServiceType,
                        serviceIdentityId,
                        role,
                        createdByUserId,
                        now);
                }

                using (var insertAgent = connection.CreateCommand())
                {
                    insertAgent.Transaction = transaction;
                    insertAgent.CommandText = """
                        INSERT INTO organization_agents (
                            agent_id, service_identity_id, current_instruction_revision)
                        VALUES ($id, $service, 1);
                        """;
                    Add(insertAgent, "$id", agentId);
                    Add(insertAgent, "$service", serviceIdentityId);
                    insertAgent.ExecuteNonQuery();
                }

                using (var insertRevision = connection.CreateCommand())
                {
                    insertRevision.Transaction = transaction;
                    insertRevision.CommandText = """
                        INSERT INTO organization_agent_revisions (
                            agent_id, revision, instructions, instructions_sha256,
                            created_by_user_id, created_at)
                        VALUES ($agent, 1, $instructions, $sha, $by, $now);
                        """;
                    Add(insertRevision, "$agent", agentId);
                    Add(insertRevision, "$instructions", normalizedInstructions);
                    Add(insertRevision, "$sha", instructionsSha256);
                    Add(insertRevision, "$by", createdByUserId);
                    Add(insertRevision, "$now", now);
                    insertRevision.ExecuteNonQuery();
                }

                InsertServiceToken(
                    connection,
                    transaction,
                    serviceIdentityId,
                    organizationId,
                    tokenId,
                    string.IsNullOrWhiteSpace(tokenName) ? cleanName : tokenName!.Trim(),
                    tokenPrefix,
                    tokenHash,
                    cleanScopes,
                    createdByUserId,
                    now,
                    expiresAt);
                transaction.Commit();
            }

            return GetAgent(organizationId, agentId)
                ?? throw new InvalidOperationException("The created agent could not be read.");
        }
    }

    public AgentRecord? UpdateAgentDetails(
        string organizationId,
        string agentId,
        string name,
        string? description)
    {
        var cleanName = AgentRules.NormalizeName(name);
        var cleanDescription = AgentRules.NormalizeDescription(description);
        lock (_gate)
        {
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                string? serviceIdentityId;
                string? status;
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = """
                        SELECT a.service_identity_id, si.status
                        FROM organization_agents a
                        JOIN service_identities si
                            ON si.service_identity_id = a.service_identity_id
                        WHERE si.organization_id = $org AND a.agent_id = $id;
                        """;
                    Add(read, "$org", organizationId);
                    Add(read, "$id", agentId);
                    using var reader = read.ExecuteReader();
                    if (!reader.Read())
                    {
                        return null;
                    }

                    serviceIdentityId = reader.GetString(0);
                    status = reader.GetString(1);
                }

                if (string.Equals(status, "revoked", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("A revoked agent cannot be updated.");
                }

                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE service_identities
                        SET name = $name, description = $description, updated_at = $updated
                        WHERE service_identity_id = $id AND status != 'revoked';
                        """;
                    Add(update, "$name", cleanName);
                    Add(update, "$description", cleanDescription);
                    Add(update, "$updated", Timestamp(DateTimeOffset.UtcNow));
                    Add(update, "$id", serviceIdentityId);
                    update.ExecuteNonQuery();
                }

                transaction.Commit();
            }

            return GetAgent(organizationId, agentId);
        }
    }

    public AgentUpdateResult? UpdateAgent(
        string organizationId,
        string agentId,
        bool updateDetails,
        string? name,
        string? description,
        bool updateInstructions,
        string? instructions,
        bool updateRoles,
        IReadOnlyList<string>? roles,
        string? createdByUserId)
    {
        var cleanName = updateDetails ? AgentRules.NormalizeName(name) : null;
        var cleanDescription = updateDetails ? AgentRules.NormalizeDescription(description) : null;
        string? normalizedInstructions = null;
        string? instructionsSha256 = null;
        if (updateInstructions)
        {
            (normalizedInstructions, instructionsSha256) = AgentInstructions.Normalize(instructions);
        }

        var cleanRoles = updateRoles ? AgentRules.NormalizeRoles(roles ?? []) : null;
        lock (_gate)
        {
            int previousRevision = 0;
            var instructionsChanged = false;
            AgentRevisionRecord? newRevision = null;
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                string serviceIdentityId;
                int currentRevision;
                string currentInstructions;
                string currentSha256;
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = """
                        SELECT a.service_identity_id, si.status,
                            a.current_instruction_revision,
                            r.instructions, r.instructions_sha256
                        FROM organization_agents a
                        JOIN service_identities si
                            ON si.service_identity_id = a.service_identity_id
                        JOIN organization_agent_revisions r
                            ON r.agent_id = a.agent_id
                           AND r.revision = a.current_instruction_revision
                        WHERE si.organization_id = $org AND a.agent_id = $id;
                        """;
                    Add(read, "$org", organizationId);
                    Add(read, "$id", agentId);
                    using var reader = read.ExecuteReader();
                    if (!reader.Read())
                    {
                        return null;
                    }

                    serviceIdentityId = reader.GetString(0);
                    var status = reader.GetString(1);
                    currentRevision = reader.GetInt32(2);
                    currentInstructions = reader.GetString(3);
                    currentSha256 = reader.GetString(4);
                    if (string.Equals(status, "revoked", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("A revoked agent cannot be updated.");
                    }
                }

                AgentInstructions.Verify(currentInstructions, currentSha256);
                var nowValue = DateTimeOffset.UtcNow;
                var now = Timestamp(nowValue);
                instructionsChanged = updateInstructions
                    && !string.Equals(
                        normalizedInstructions,
                        currentInstructions,
                        StringComparison.Ordinal);
                previousRevision = currentRevision;

                if (updateDetails)
                {
                    using var update = connection.CreateCommand();
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE service_identities
                        SET name = $name, description = $description, updated_at = $updated
                        WHERE service_identity_id = $id AND status != 'revoked';
                        """;
                    Add(update, "$name", cleanName);
                    Add(update, "$description", cleanDescription);
                    Add(update, "$updated", now);
                    Add(update, "$id", serviceIdentityId);
                    update.ExecuteNonQuery();
                }

                if (instructionsChanged)
                {
                    var revision = currentRevision + 1;
                    using (var insert = connection.CreateCommand())
                    {
                        insert.Transaction = transaction;
                        insert.CommandText = """
                            INSERT INTO organization_agent_revisions (
                                agent_id, revision, instructions, instructions_sha256,
                                created_by_user_id, created_at)
                            VALUES ($agent, $revision, $instructions, $sha, $by, $now);
                            """;
                        Add(insert, "$agent", agentId);
                        Add(insert, "$revision", revision);
                        Add(insert, "$instructions", normalizedInstructions);
                        Add(insert, "$sha", instructionsSha256);
                        Add(insert, "$by", createdByUserId);
                        Add(insert, "$now", now);
                        insert.ExecuteNonQuery();
                    }

                    using (var update = connection.CreateCommand())
                    {
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE organization_agents
                            SET current_instruction_revision = $revision
                            WHERE agent_id = $id;
                            """;
                        Add(update, "$revision", revision);
                        Add(update, "$id", agentId);
                        update.ExecuteNonQuery();
                    }

                    newRevision = new AgentRevisionRecord(
                        agentId,
                        revision,
                        normalizedInstructions!,
                        instructionsSha256!,
                        createdByUserId,
                        nowValue);
                }

                if (updateRoles)
                {
                    ReplaceRoleAssignments(
                        connection,
                        transaction,
                        organizationId,
                        "organization",
                        organizationId,
                        RbacPrincipal.ServiceType,
                        serviceIdentityId,
                        cleanRoles!,
                        createdByUserId);
                }

                transaction.Commit();
            }

            var agent = GetAgent(organizationId, agentId)
                ?? throw new InvalidOperationException("The updated agent could not be read.");
            return new AgentUpdateResult(
                agent,
                updateDetails,
                instructionsChanged,
                newRevision,
                previousRevision,
                updateRoles);
        }
    }

    public AgentInstructionsUpdateResult? UpdateAgentInstructions(
        string organizationId,
        string agentId,
        string? instructions,
        string? createdByUserId)
    {
        var (normalizedInstructions, instructionsSha256) = AgentInstructions.Normalize(instructions);
        lock (_gate)
        {
            int previousRevision;
            var changed = false;
            AgentRevisionRecord? newRevision = null;
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                string? status;
                int currentRevision;
                string currentInstructions;
                string currentSha256;
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = """
                        SELECT si.status, a.current_instruction_revision,
                            r.instructions, r.instructions_sha256
                        FROM organization_agents a
                        JOIN service_identities si
                            ON si.service_identity_id = a.service_identity_id
                        JOIN organization_agent_revisions r
                            ON r.agent_id = a.agent_id
                           AND r.revision = a.current_instruction_revision
                        WHERE si.organization_id = $org AND a.agent_id = $id;
                        """;
                    Add(read, "$org", organizationId);
                    Add(read, "$id", agentId);
                    using var reader = read.ExecuteReader();
                    if (!reader.Read())
                    {
                        return null;
                    }

                    status = reader.GetString(0);
                    currentRevision = reader.GetInt32(1);
                    currentInstructions = reader.GetString(2);
                    currentSha256 = reader.GetString(3);
                }

                if (string.Equals(status, "revoked", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("A revoked agent cannot be updated.");
                }

                AgentInstructions.Verify(currentInstructions, currentSha256);
                previousRevision = currentRevision;
                if (!string.Equals(normalizedInstructions, currentInstructions, StringComparison.Ordinal))
                {
                    changed = true;
                    var revision = currentRevision + 1;
                    var nowValue = DateTimeOffset.UtcNow;
                    var now = Timestamp(nowValue);
                    using (var insert = connection.CreateCommand())
                    {
                        insert.Transaction = transaction;
                        insert.CommandText = """
                            INSERT INTO organization_agent_revisions (
                                agent_id, revision, instructions, instructions_sha256,
                                created_by_user_id, created_at)
                            VALUES ($agent, $revision, $instructions, $sha, $by, $now);
                            """;
                        Add(insert, "$agent", agentId);
                        Add(insert, "$revision", revision);
                        Add(insert, "$instructions", normalizedInstructions);
                        Add(insert, "$sha", instructionsSha256);
                        Add(insert, "$by", createdByUserId);
                        Add(insert, "$now", now);
                        insert.ExecuteNonQuery();
                    }

                    using (var update = connection.CreateCommand())
                    {
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE organization_agents
                            SET current_instruction_revision = $revision
                            WHERE agent_id = $id;
                            """;
                        Add(update, "$revision", revision);
                        Add(update, "$id", agentId);
                        update.ExecuteNonQuery();
                    }

                    newRevision = new AgentRevisionRecord(
                        agentId,
                        revision,
                        normalizedInstructions,
                        instructionsSha256,
                        createdByUserId,
                        nowValue);
                }

                transaction.Commit();
            }

            var agent = GetAgent(organizationId, agentId)
                ?? throw new InvalidOperationException("The updated agent could not be read.");
            return new AgentInstructionsUpdateResult(agent, changed, newRevision, previousRevision);
        }
    }

    public void RollbackAgentRevision(
        string organizationId,
        string agentId,
        int revision,
        int previousRevision)
    {
        if (revision <= 1 || previousRevision <= 0 || revision <= previousRevision)
        {
            return;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            int? currentRevision = null;
            using (var read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = """
                    SELECT a.current_instruction_revision
                    FROM organization_agents a
                    JOIN service_identities si
                        ON si.service_identity_id = a.service_identity_id
                    WHERE si.organization_id = $org AND a.agent_id = $id;
                    """;
                Add(read, "$org", organizationId);
                Add(read, "$id", agentId);
                var value = read.ExecuteScalar();
                if (value is not null and not DBNull)
                {
                    currentRevision = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                }
            }

            if (currentRevision is null || currentRevision != revision)
            {
                return;
            }

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM organization_agent_revisions
                    WHERE agent_id = $id AND revision = $revision;
                    """;
                Add(delete, "$id", agentId);
                Add(delete, "$revision", revision);
                delete.ExecuteNonQuery();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organization_agents
                    SET current_instruction_revision = $previous
                    WHERE agent_id = $id AND current_instruction_revision = $revision;
                    """;
                Add(update, "$previous", previousRevision);
                Add(update, "$id", agentId);
                Add(update, "$revision", revision);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public AgentRecord? SetAgentOrganizationRoles(
        string organizationId,
        string agentId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        var cleanRoles = AgentRules.NormalizeRoles(roles);
        lock (_gate)
        {
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                string? serviceIdentityId;
                string? status;
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = """
                        SELECT a.service_identity_id, si.status
                        FROM organization_agents a
                        JOIN service_identities si
                            ON si.service_identity_id = a.service_identity_id
                        WHERE si.organization_id = $org AND a.agent_id = $id;
                        """;
                    Add(read, "$org", organizationId);
                    Add(read, "$id", agentId);
                    using var reader = read.ExecuteReader();
                    if (!reader.Read())
                    {
                        return null;
                    }

                    serviceIdentityId = reader.GetString(0);
                    status = reader.GetString(1);
                }

                if (string.Equals(status, "revoked", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("A revoked agent cannot be updated.");
                }

                ReplaceRoleAssignments(
                    connection,
                    transaction,
                    organizationId,
                    "organization",
                    organizationId,
                    RbacPrincipal.ServiceType,
                    serviceIdentityId,
                    cleanRoles,
                    assignedByUserId);
                transaction.Commit();
            }

            return GetAgent(organizationId, agentId);
        }
    }

    public AgentStatusChange? ChangeAgentStatus(
        string organizationId,
        string agentId,
        string targetStatus)
    {
        if (targetStatus is not ("active" or "disabled" or "revoked"))
        {
            throw new ArgumentException("Unsupported agent status.", nameof(targetStatus));
        }

        lock (_gate)
        {
            string? serviceIdentityId = null;
            string? previousStatus = null;
            var changed = false;
            var revokedTokenIds = new List<string>();
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = """
                        SELECT a.service_identity_id, si.status
                        FROM organization_agents a
                        JOIN service_identities si
                            ON si.service_identity_id = a.service_identity_id
                        WHERE si.organization_id = $org AND a.agent_id = $id;
                        """;
                    Add(read, "$org", organizationId);
                    Add(read, "$id", agentId);
                    using var reader = read.ExecuteReader();
                    if (!reader.Read())
                    {
                        return null;
                    }

                    serviceIdentityId = reader.GetString(0);
                    previousStatus = reader.GetString(1);
                }

                if (string.Equals(previousStatus, "revoked", StringComparison.Ordinal)
                    && targetStatus is "active" or "disabled")
                {
                    throw new InvalidOperationException(
                        targetStatus == "active"
                            ? "A revoked agent cannot be enabled."
                            : "A revoked agent cannot be disabled.");
                }

                if (!string.Equals(previousStatus, targetStatus, StringComparison.Ordinal))
                {
                    changed = true;
                    var now = Timestamp(DateTimeOffset.UtcNow);
                    if (targetStatus == "revoked")
                    {
                        using (var readTokens = connection.CreateCommand())
                        {
                            readTokens.Transaction = transaction;
                            readTokens.CommandText = """
                                SELECT token_id FROM service_identity_tokens
                                WHERE service_identity_id = $service AND revoked_at IS NULL
                                ORDER BY token_id;
                                """;
                            Add(readTokens, "$service", serviceIdentityId);
                            using var tokenReader = readTokens.ExecuteReader();
                            while (tokenReader.Read())
                            {
                                revokedTokenIds.Add(tokenReader.GetString(0));
                            }
                        }

                        using var revokeIdentity = connection.CreateCommand();
                        revokeIdentity.Transaction = transaction;
                        revokeIdentity.CommandText = """
                            UPDATE service_identities
                            SET status = 'revoked', updated_at = $now,
                                revoked_at = COALESCE(revoked_at, $now)
                            WHERE organization_id = $org
                              AND service_identity_id = $id;
                            """;
                        Add(revokeIdentity, "$now", now);
                        Add(revokeIdentity, "$org", organizationId);
                        Add(revokeIdentity, "$id", serviceIdentityId);
                        revokeIdentity.ExecuteNonQuery();
                        RevokeServiceTokens(connection, transaction, serviceIdentityId, now);
                    }
                    else
                    {
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE service_identities
                            SET status = $status, updated_at = $now
                            WHERE organization_id = $org
                              AND service_identity_id = $id
                              AND status != 'revoked';
                            """;
                        Add(update, "$status", targetStatus);
                        Add(update, "$now", now);
                        Add(update, "$org", organizationId);
                        Add(update, "$id", serviceIdentityId);
                        update.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
            }

            var agent = GetAgent(organizationId, agentId)
                ?? throw new InvalidOperationException("The changed agent could not be read.");
            return new AgentStatusChange(agent, previousStatus!, changed, revokedTokenIds);
        }
    }
}
