using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    private const string AgentSelect = """
        SELECT a.agent_id, a.service_identity_id, si.organization_id, si.name,
            si.description, si.status, si.created_by_user_id, si.created_at,
            si.updated_at, a.current_instruction_revision, r.instructions,
            r.instructions_sha256, r.created_at
        FROM organization_agents a
        JOIN service_identities si
            ON si.service_identity_id = a.service_identity_id
        JOIN organization_agent_revisions r
            ON r.agent_id = a.agent_id
           AND r.revision = a.current_instruction_revision
        """;

    public IReadOnlyList<AgentRecord> ListAgents(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = AgentSelect
                + """

                    WHERE si.organization_id = $org
                    ORDER BY si.created_at, a.agent_id;
                    """;
            Add(command, "$org", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<AgentRecord>();
            while (reader.Read())
            {
                rows.Add(ReadAgent(reader));
            }

            reader.Close();
            return rows
                .Select(agent => agent with
                {
                    OrganizationRoles = ReadActiveRoles(
                        connection,
                        "organization",
                        organizationId,
                        RbacPrincipal.ServiceType,
                        agent.ServiceIdentityId),
                })
                .ToArray();
        }
    }

    public AgentRecord? GetAgent(string organizationId, string agentId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return FindAgent(connection, organizationId, agentId);
        }
    }

    public AgentRecord? GetAgentByServiceIdentityId(string serviceIdentityId)
    {
        lock (_gate)
        {
            using var connection = Open();
            string? organizationId;
            string? agentId;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT si.organization_id, a.agent_id
                    FROM organization_agents a
                    JOIN service_identities si
                        ON si.service_identity_id = a.service_identity_id
                    WHERE a.service_identity_id = $service;
                    """;
                Add(command, "$service", serviceIdentityId);
                using var reader = command.ExecuteReader();
                if (!reader.Read())
                {
                    return null;
                }

                organizationId = reader.GetString(0);
                agentId = reader.GetString(1);
            }

            return FindAgent(connection, organizationId, agentId);
        }
    }

    public string? GetAgentIdForServiceIdentity(string serviceIdentityId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return GetAgentIdForServiceIdentity(connection, serviceIdentityId);
        }
    }

    private static string? GetAgentIdForServiceIdentity(
        SqliteConnection connection,
        string serviceIdentityId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT agent_id FROM organization_agents WHERE service_identity_id = $service;";
        Add(command, "$service", serviceIdentityId);
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? null
            : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public AgentRevisionRecord? GetAgentRevision(
        string organizationId,
        string agentId,
        int revision)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT r.agent_id, r.revision, r.instructions, r.instructions_sha256,
                    r.created_by_user_id, r.created_at
                FROM organization_agent_revisions r
                JOIN organization_agents a ON a.agent_id = r.agent_id
                JOIN service_identities si
                    ON si.service_identity_id = a.service_identity_id
                WHERE si.organization_id = $org
                  AND a.agent_id = $id
                  AND r.revision = $revision;
                """;
            Add(command, "$org", organizationId);
            Add(command, "$id", agentId);
            Add(command, "$revision", revision);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadAgentRevision(reader) : null;
        }
    }

    public IReadOnlyList<AgentRevisionRecord> ListAgentRevisions(
        string organizationId,
        string agentId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT r.agent_id, r.revision, r.instructions, r.instructions_sha256,
                    r.created_by_user_id, r.created_at
                FROM organization_agent_revisions r
                JOIN organization_agents a ON a.agent_id = r.agent_id
                JOIN service_identities si
                    ON si.service_identity_id = a.service_identity_id
                WHERE si.organization_id = $org
                  AND a.agent_id = $id
                ORDER BY r.revision ASC;
                """;
            Add(command, "$org", organizationId);
            Add(command, "$id", agentId);
            using var reader = command.ExecuteReader();
            var rows = new List<AgentRevisionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadAgentRevision(reader));
            }

            return rows;
        }
    }

    private static AgentRecord? FindAgent(
        SqliteConnection connection,
        string organizationId,
        string agentId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = AgentSelect
            + """

                WHERE si.organization_id = $org AND a.agent_id = $id;
                """;
        Add(command, "$org", organizationId);
        Add(command, "$id", agentId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var agent = ReadAgent(reader);
        reader.Close();
        return agent with
        {
            OrganizationRoles = ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                RbacPrincipal.ServiceType,
                agent.ServiceIdentityId),
        };
    }

    private static AgentRecord ReadAgent(SqliteDataReader reader)
    {
        var agentId = reader.GetString(0);
        var serviceIdentityId = reader.GetString(1);
        var organizationId = reader.GetString(2);
        var name = reader.GetString(3);
        var description = reader.IsDBNull(4) ? null : reader.GetString(4);
        var status = reader.GetString(5);
        var createdByUserId = reader.IsDBNull(6) ? null : reader.GetString(6);
        var createdAt = Parse(reader.GetString(7));
        var identityUpdatedAt = Parse(reader.GetString(8));
        var currentRevision = reader.GetInt32(9);
        var instructions = reader.GetString(10);
        var instructionsSha256 = reader.GetString(11);
        var revisionCreatedAt = Parse(reader.GetString(12));
        AgentInstructions.Verify(instructions, instructionsSha256);
        return new AgentRecord(
            agentId,
            serviceIdentityId,
            organizationId,
            name,
            description,
            status,
            createdByUserId,
            createdAt,
            identityUpdatedAt > revisionCreatedAt ? identityUpdatedAt : revisionCreatedAt,
            [],
            currentRevision,
            instructions,
            instructionsSha256);
    }

    private static AgentRevisionRecord ReadAgentRevision(SqliteDataReader reader)
    {
        var record = new AgentRevisionRecord(
            reader.GetString(0),
            reader.GetInt32(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            Parse(reader.GetString(5)));
        AgentInstructions.Verify(record.Instructions, record.InstructionsSha256);
        return record;
    }
}
