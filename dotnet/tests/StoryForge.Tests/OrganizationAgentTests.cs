using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class OrganizationAgentTests
{
    [Fact]
    public void Migration_creates_agent_tables_constraints_and_foreign_keys()
    {
        using var data = new TempDirectory();
        var appDb = Path.Combine(data.Path, "app.db");
        var store = new SecurityStore(appDb);

        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info(organization_agents);";
            using var reader = command.ExecuteReader();
            var agentColumns = new List<string>();
            while (reader.Read())
            {
                agentColumns.Add(reader.GetString(1));
            }

            Assert.Contains("agent_id", agentColumns);
            Assert.Contains("service_identity_id", agentColumns);
            Assert.Contains("current_instruction_revision", agentColumns);
        }

        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info(organization_agent_revisions);";
            using var reader = command.ExecuteReader();
            var revisionColumns = new List<string>();
            while (reader.Read())
            {
                revisionColumns.Add(reader.GetString(1));
            }

            Assert.Contains("agent_id", revisionColumns);
            Assert.Contains("revision", revisionColumns);
            Assert.Contains("instructions", revisionColumns);
            Assert.Contains("instructions_sha256", revisionColumns);
            Assert.Contains("created_by_user_id", revisionColumns);
            Assert.Contains("created_at", revisionColumns);
        }

        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA foreign_keys = ON;";
                pragma.ExecuteNonQuery();
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO organization_agent_revisions (
                    agent_id, revision, instructions, instructions_sha256,
                    created_by_user_id, created_at)
                VALUES ('agent_missing', 1, 'orphan', 'bad', 'user', $now);
                """;
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        }

        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA foreign_keys = ON;";
                pragma.ExecuteNonQuery();
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO organization_agents (
                    agent_id, service_identity_id, current_instruction_revision)
                VALUES ('agent_orphan', 'svc_missing', 1);
                """;
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        }

        var reopened = new SecurityStore(appDb);
        Assert.Empty(reopened.ListAgents(OrganizationIds.LocalOrganization));
    }

    [Fact]
    public void Instructions_normalize_enforce_size_and_verify_hashes()
    {
        var (normalized, hash) = AgentInstructions.Normalize(
            "Line 1\r\nLine 2\rLine 3\n\tTab");
        Assert.Equal("Line 1\nLine 2\nLine 3\n\tTab", normalized);
        var expectedHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))
            .ToLowerInvariant();
        Assert.Equal(expectedHash, hash);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, hash.ToLowerInvariant());

        Assert.Throws<ArgumentException>(() => AgentInstructions.Normalize("bad\u0001text"));
        Assert.Throws<ArgumentException>(() => AgentInstructions.Normalize("bad\u0000text"));
        Assert.Throws<ArgumentException>(() => AgentInstructions.Normalize("bad\uD800text"));
        Assert.Throws<ArgumentException>(() => AgentInstructions.Normalize(null));
        Assert.Throws<ArgumentException>(() => AgentInstructions.Normalize(" \r\n\t "));

        var exactBytes = new string('a', 65534) + "é";
        var (accepted, _) = AgentInstructions.Normalize(exactBytes);
        Assert.Equal(65536, Encoding.UTF8.GetByteCount(accepted));
        Assert.Throws<ArgumentException>(() =>
            AgentInstructions.Normalize(new string('a', 65535) + "é"));
        Assert.Throws<ArgumentException>(() =>
            AgentInstructions.Normalize(new string('a', 65537)));

        using var harness = new Harness();
        var created = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Revision agent",
                null,
                "First\r\nline",
                []));
        Assert.Equal("First\nline", created.Agent.Instructions);
        Assert.Equal(1, created.Agent.CurrentInstructionRevision);
        var first = harness.Store.GetAgentRevision(
            harness.OrganizationId,
            created.Agent.AgentId,
            1);
        Assert.NotNull(first);
        Assert.Equal("First\nline", first!.Instructions);
        Assert.Equal(created.Agent.InstructionsSha256, first.InstructionsSha256);

        var noOp = harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            created.Agent.AgentId,
            "First\nline");
        Assert.NotNull(noOp);
        Assert.False(noOp!.Changed);
        Assert.Null(noOp.NewRevision);
        Assert.Equal(1, noOp.Agent.CurrentInstructionRevision);
        Assert.Single(harness.Agents.ListAgentRevisions(
            harness.OrganizationId,
            created.Agent.AgentId));

        var changed = harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            created.Agent.AgentId,
            "Second\rline");
        Assert.NotNull(changed);
        Assert.True(changed!.Changed);
        Assert.Equal(2, changed.Agent.CurrentInstructionRevision);
        Assert.Equal(2, changed.NewRevision!.Revision);
        Assert.Equal("Second\nline", changed.NewRevision.Instructions);
        Assert.Equal("Second\nline", changed.Agent.Instructions);
        Assert.Equal(1, changed.PreviousRevision);
        Assert.Equal(
            "First\nline",
            harness.Store.GetAgentRevision(
                harness.OrganizationId,
                created.Agent.AgentId,
                1)!.Instructions);

        harness.Store.RollbackAgentRevision(
            harness.OrganizationId,
            created.Agent.AgentId,
            2,
            1);
        var afterRollback = harness.Agents.GetAgent(
            harness.OrganizationId,
            created.Agent.AgentId)!;
        Assert.Equal(1, afterRollback.CurrentInstructionRevision);
        Assert.Equal("First\nline", afterRollback.Instructions);
        Assert.Equal(
            "First\nline",
            Assert.Single(harness.Agents.ListAgentRevisions(
                harness.OrganizationId,
                created.Agent.AgentId)).Instructions);
        var changedAgain = harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            created.Agent.AgentId,
            "Second\rline");
        Assert.True(changedAgain!.Changed);
        Assert.Equal(2, changedAgain.Agent.CurrentInstructionRevision);

        var repeat = harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            created.Agent.AgentId,
            "Second\r\nline");
        Assert.NotNull(repeat);
        Assert.False(repeat!.Changed);
        Assert.Equal(2, harness.Agents.ListAgentRevisions(
            harness.OrganizationId,
            created.Agent.AgentId).Count);
        Assert.Throws<ArgumentException>(() => harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            created.Agent.AgentId,
            new string('a', 65537)));
        Assert.Equal(2, harness.Agents.GetAgent(
            harness.OrganizationId,
            created.Agent.AgentId)!.CurrentInstructionRevision);

        using (var connection = new SqliteConnection($"Data Source={harness.AppDb}"))
        {
            connection.Open();
            using var tamper = connection.CreateCommand();
            tamper.CommandText = """
                UPDATE organization_agent_revisions
                SET instructions = 'tampered'
                WHERE agent_id = $id AND revision = 2;
                """;
            tamper.Parameters.AddWithValue("$id", created.Agent.AgentId);
            tamper.ExecuteNonQuery();
        }

        Assert.Throws<InvalidOperationException>(() =>
            harness.Store.GetAgent(harness.OrganizationId, created.Agent.AgentId));
        Assert.Throws<InvalidOperationException>(() =>
            harness.Store.GetAgentRevision(
                harness.OrganizationId,
                created.Agent.AgentId,
                2));
    }

    [Fact]
    public void Create_agent_is_atomic_and_enforces_token_and_role_rules()
    {
        using var harness = new Harness();
        var created = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Writer agent",
                "  A description  ",
                "Initial instructions",
                [],
                TokenName: "Writer token"));
        var agent = created.Agent;
        Assert.StartsWith("agent_", agent.AgentId, StringComparison.Ordinal);
        Assert.StartsWith("svc_", agent.ServiceIdentityId, StringComparison.Ordinal);
        Assert.Equal("active", agent.Status);
        Assert.Equal("A description", agent.Description);
        Assert.Empty(agent.OrganizationRoles);
        Assert.Equal(1, agent.CurrentInstructionRevision);
        Assert.True(agent.UpdatedAt >= agent.CreatedAt);

        Assert.Contains("read", created.Scopes);
        Assert.Contains("agent", created.Scopes);
        Assert.Equal(2, created.Scopes.Length);
        Assert.StartsWith("sf_svc_", created.Token, StringComparison.Ordinal);
        Assert.Equal(11, created.TokenPrefix.Length);
        Assert.Equal(created.Token[..11], created.TokenPrefix);
        var tokens = harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId);
        var token = Assert.Single(tokens);
        Assert.Null(token.RevokedAt);
        Assert.Equal(new[] { "read", "agent" }, token.Scopes);
        Assert.Equal("Writer token", token.Name);
        Assert.NotNull(harness.Store.FindServiceToken(PasswordHash.Hash(created.Token)));

        var createdAudit = harness.AuditEvents("agents")
            .Single(item => item.EventType == "agent.created"
                && item.Target?.Id == agent.AgentId);
        Assert.Equal("info", createdAudit.Severity);
        Assert.Equal("agent", createdAudit.Target?.Type);
        Assert.Equal("create", createdAudit.Action);
        Assert.Equal(1, createdAudit.Metadata.GetProperty("revision").GetInt32());
        Assert.Equal(
            agent.InstructionsSha256,
            createdAudit.Metadata.GetProperty("instructionsSha256").GetString());
        Assert.Equal(
            agent.AgentId,
            harness.Store.GetAgentIdForServiceIdentity(agent.ServiceIdentityId));
        Assert.Null(harness.Store.GetAgent("org_other", agent.AgentId));
        Assert.Empty(harness.Store.ListAgents("org_other"));
        using (var connection = new SqliteConnection($"Data Source={harness.AppDb}"))
        {
            connection.Open();
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
            using var duplicate = connection.CreateCommand();
            duplicate.CommandText = """
                INSERT INTO organization_agents (
                    agent_id, service_identity_id, current_instruction_revision)
                VALUES ('agent_duplicate', $service, 1);
                """;
            duplicate.Parameters.AddWithValue("$service", agent.ServiceIdentityId);
            Assert.Throws<SqliteException>(() => duplicate.ExecuteNonQuery());
        }

        Assert.Throws<ArgumentException>(() => harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Owner agent",
                null,
                "Instructions",
                [RbacRoles.Owner])));
        Assert.Throws<ArgumentException>(() => harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Control agent",
                null,
                "Bad\u0001instructions",
                [])));
        Assert.Throws<ArgumentException>(() => AgentTokenRules.Validate(["read", "run"]));
        Assert.Throws<ArgumentException>(() => AgentTokenRules.Validate(["read", "agent", "admin"]));
        Assert.Throws<ArgumentException>(() => AgentTokenRules.Validate([]));
        Assert.Throws<ArgumentException>(() => harness.Store.CreateAgent(
            harness.OrganizationId,
            "Bad scopes",
            null,
            "Instructions",
            [],
            UserIds.LocalOwner,
            "st_bad_scopes",
            "Bad scopes",
            "sf_svc_bad",
            PasswordHash.Hash("bad-scope-token"),
            ["read", "run"],
            null));
        Assert.Single(harness.Agents.ListAgents(harness.OrganizationId));

        var countsBefore = new Dictionary<string, long>
        {
            ["organization_agents"] = CountRows(harness.AppDb, "organization_agents"),
            ["organization_agent_revisions"] = CountRows(
                harness.AppDb,
                "organization_agent_revisions"),
            ["service_identities"] = CountRows(harness.AppDb, "service_identities"),
            ["service_identity_tokens"] = CountRows(
                harness.AppDb,
                "service_identity_tokens"),
            ["role_assignments"] = CountRows(harness.AppDb, "role_assignments"),
        };
        Assert.Throws<SqliteException>(() => harness.Store.CreateAgent(
            harness.OrganizationId,
            "Duplicate token agent",
            null,
            "Instructions",
            [RbacRoles.Viewer],
            UserIds.LocalOwner,
            "st_duplicate",
            "Duplicate token agent",
            "sf_svc_dup",
            PasswordHash.Hash(created.Token),
            ["read", "agent"],
            null));
        Assert.Equal(
            countsBefore["organization_agents"],
            CountRows(harness.AppDb, "organization_agents"));
        Assert.Equal(
            countsBefore["organization_agent_revisions"],
            CountRows(harness.AppDb, "organization_agent_revisions"));
        Assert.Equal(
            countsBefore["service_identities"],
            CountRows(harness.AppDb, "service_identities"));
        Assert.Equal(
            countsBefore["service_identity_tokens"],
            CountRows(harness.AppDb, "service_identity_tokens"));
        Assert.Equal(
            countsBefore["role_assignments"],
            CountRows(harness.AppDb, "role_assignments"));
        Assert.DoesNotContain(
            harness.Agents.ListAgents(harness.OrganizationId),
            item => item.Name == "Duplicate token agent");

        var rollbackAgent = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Rollback agent",
                null,
                "Rollback instructions",
                [RbacRoles.Viewer]));
        harness.Store.DeleteServiceIdentityForRollback(
            rollbackAgent.Agent.ServiceIdentityId);
        Assert.Null(harness.Store.GetAgent(
            harness.OrganizationId,
            rollbackAgent.Agent.AgentId));
        Assert.Empty(harness.Store.ListServiceIdentityTokens(
            rollbackAgent.Agent.ServiceIdentityId));
        Assert.DoesNotContain(
            harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId),
            item => item.RevokedAt is not null);
        Assert.NotNull(harness.Store.GetAgent(harness.OrganizationId, agent.AgentId));
    }

    [Fact]
    public void Lifecycle_tokens_auth_and_audit_follow_agent_rules()
    {
        using var harness = new Harness();
        var created = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Lifecycle agent",
                null,
                "Lifecycle instructions",
                [RbacRoles.Administrator]));
        var agent = created.Agent;

        var plainRaw = "sf_svc_plain_token_for_test";
        var plainIdentity = harness.Store.CreateServiceIdentity(
            harness.OrganizationId,
            "Plain service",
            null,
            [RbacRoles.Viewer],
            UserIds.LocalOwner,
            "st_plain",
            plainRaw[..11],
            PasswordHash.Hash(plainRaw),
            ["read"],
            null);
        var plainAuth = Authenticate(harness, plainRaw);
        Assert.NotNull(plainAuth);
        Assert.Null(plainAuth!.AgentId);

        var auth = Authenticate(harness, created.Token);
        Assert.NotNull(auth);
        Assert.Equal(agent.AgentId, auth!.AgentId);
        Assert.Equal(agent.ServiceIdentityId, auth.ServiceIdentityId);
        Assert.Contains("read", auth.Scopes);
        Assert.Contains("agent", auth.Scopes);
        Assert.DoesNotContain("run", auth.Scopes);
        Assert.DoesNotContain("approve", auth.Scopes);
        Assert.Equal(
            agent.AgentId,
            harness.Store.GetAgentByServiceIdentityId(agent.ServiceIdentityId)!.AgentId);
        Assert.Throws<ArgumentException>(() => harness.Store.CreateServiceIdentityToken(
            harness.OrganizationId,
            agent.ServiceIdentityId,
            "st_bad_agent_scope",
            "Bad agent token",
            "sf_svc_bad1",
            PasswordHash.Hash("bad-agent-scope-token"),
            ["read", "run"],
            UserIds.LocalOwner,
            null,
            revokeExisting: true));
        Assert.Throws<InvalidOperationException>(() => harness.Store.CreateServiceIdentityToken(
            harness.OrganizationId,
            agent.ServiceIdentityId,
            "st_second_agent",
            "Second agent token",
            "sf_svc_bad2",
            PasswordHash.Hash("second-agent-token"),
            ["read", "agent"],
            UserIds.LocalOwner,
            null,
            revokeExisting: false));
        var unchangedToken = Assert.Single(
            harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId));
        Assert.Equal(created.TokenId, unchangedToken.TokenId);
        Assert.Null(unchangedToken.RevokedAt);
        Assert.True(harness.Store.SetServiceIdentityStatus(
            harness.OrganizationId,
            agent.ServiceIdentityId,
            "disabled",
            revokeTokens: true));
        Assert.Equal("disabled", harness.Store.GetAgent(
            harness.OrganizationId,
            agent.AgentId)!.Status);
        Assert.Null(harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId)
            .Single(item => item.TokenId == created.TokenId).RevokedAt);
        Assert.True(harness.Store.SetServiceIdentityStatus(
            harness.OrganizationId,
            agent.ServiceIdentityId,
            "active",
            revokeTokens: true));
        Assert.Equal("active", harness.Store.GetAgent(
            harness.OrganizationId,
            agent.AgentId)!.Status);
        Assert.Equal(agent.AgentId, Authenticate(harness, created.Token)!.AgentId);

        var disabled = harness.Agents.DisableAgent(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId);
        Assert.Equal("disabled", disabled!.Status);
        Assert.Null(Authenticate(harness, created.Token));
        var retainedTokens = harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId);
        var retained = Assert.Single(retainedTokens);
        Assert.Null(retained.RevokedAt);
        Assert.Single(harness.Agents.ListAgentRevisions(
            harness.OrganizationId,
            agent.AgentId));

        var enabled = harness.Agents.EnableAgent(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId);
        Assert.Equal("active", enabled!.Status);
        Assert.Equal(agent.AgentId, Authenticate(harness, created.Token)!.AgentId);

        var updated = harness.Agents.UpdateAgentDetails(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId,
            "Renamed agent",
            "New description");
        Assert.Equal("Renamed agent", updated!.Name);
        Assert.Equal("New description", updated.Description);

        var roles = harness.Agents.SetAgentOrganizationRoles(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId,
            [RbacRoles.Viewer, RbacRoles.Manager]);
        Assert.Equal(new[] { RbacRoles.Manager, RbacRoles.Viewer }, roles!.OrganizationRoles);

        var instructions = harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId,
            "Updated lifecycle instructions");
        Assert.True(instructions!.Changed);
        Assert.Equal(2, instructions.Agent.CurrentInstructionRevision);

        var rotated = harness.Agents.RotateAgentToken(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId);
        Assert.NotNull(rotated);
        Assert.NotEqual(created.Token, rotated!.Token);
        Assert.Equal(new[] { "read", "agent" }, rotated.Scopes);
        Assert.Equal(agent.AgentId, rotated.AgentId);
        Assert.Null(Authenticate(harness, created.Token));
        Assert.Equal(agent.AgentId, Authenticate(harness, rotated.Token)!.AgentId);
        var afterRotation = harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId);
        Assert.Equal(2, afterRotation.Count);
        Assert.Single(afterRotation, item => item.RevokedAt is null);
        Assert.Equal(
            rotated.TokenId,
            afterRotation.Single(item => item.RevokedAt is null).TokenId);
        Assert.NotNull(afterRotation.Single(item => item.TokenId == created.TokenId).RevokedAt);

        var rotatedAgain = harness.Agents.RotateAgentToken(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId);
        Assert.NotNull(rotatedAgain);
        Assert.Null(Authenticate(harness, rotated.Token));
        Assert.Equal(agent.AgentId, Authenticate(harness, rotatedAgain!.Token)!.AgentId);
        var afterSecondRotation = harness.Store.ListServiceIdentityTokens(
            agent.ServiceIdentityId);
        Assert.Equal(3, afterSecondRotation.Count);
        Assert.Equal(
            rotatedAgain.TokenId,
            Assert.Single(afterSecondRotation, item => item.RevokedAt is null).TokenId);

        var revoked = harness.Agents.RevokeAgent(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId);
        Assert.Equal("revoked", revoked!.Status);
        Assert.Null(Authenticate(harness, rotatedAgain.Token));
        Assert.All(
            harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId),
            item => Assert.NotNull(item.RevokedAt));
        Assert.Throws<InvalidOperationException>(() => harness.Agents.EnableAgent(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId));
        Assert.Throws<InvalidOperationException>(() => harness.Agents.DisableAgent(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId));
        Assert.Throws<InvalidOperationException>(() => harness.Agents.RotateAgentToken(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId));
        Assert.Throws<InvalidOperationException>(() => harness.Agents.UpdateAgentInstructions(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId,
            "Cannot change revoked agent"));
        Assert.Throws<InvalidOperationException>(() => harness.Agents.UpdateAgentDetails(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId,
            "Cannot rename",
            null));
        Assert.Throws<InvalidOperationException>(() => harness.Agents.SetAgentOrganizationRoles(
            harness.Context,
            harness.Audit,
            harness.OrganizationId,
            agent.AgentId,
            []));
        Assert.NotNull(harness.Store.GetAgent(harness.OrganizationId, agent.AgentId));
        Assert.Equal(
            2,
            harness.Agents.ListAgentRevisions(
                harness.OrganizationId,
                agent.AgentId).Count);
        Assert.NotNull(harness.Agents.GetAgentRevision(
            harness.OrganizationId,
            agent.AgentId,
            1));

        var eventTypes = harness.AuditEvents("agents")
            .Select(item => item.EventType)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("agent.created", eventTypes);
        Assert.Contains("agent.updated", eventTypes);
        Assert.Contains("agent.instructions.updated", eventTypes);
        Assert.Contains("agent.roles.updated", eventTypes);
        Assert.Contains("agent.token.rotated", eventTypes);
        Assert.Contains("agent.disabled", eventTypes);
        Assert.Contains("agent.enabled", eventTypes);
        Assert.Contains("agent.revoked", eventTypes);
    }

    [Fact]
    public void Organization_lifecycle_and_reset_preserve_agent_rows_until_reset()
    {
        using var harness = new Harness();
        var organization = harness.Store.CreateOrganization(
            "Agent organization",
            null,
            UserIds.LocalOwner);
        var created = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                organization.OrganizationId,
                "Org agent",
                null,
                "Organization instructions",
                [RbacRoles.Viewer]));
        var agent = created.Agent;
        Assert.Equal(organization.OrganizationId, agent.OrganizationId);
        Assert.Equal(agent.AgentId, Authenticate(harness, created.Token)!.AgentId);

        var snapshot = harness.Store.SnapshotOrganizationLifecycle(organization.OrganizationId);
        var removed = harness.Store.SetOrganizationStatus(
            organization.OrganizationId,
            "removed");
        Assert.Equal("removed", removed!.Status);
        Assert.Null(Authenticate(harness, created.Token));
        Assert.Equal("revoked", harness.Store.GetAgent(
            organization.OrganizationId,
            agent.AgentId)!.Status);
        Assert.NotNull(harness.Store.GetAgentRevision(
            organization.OrganizationId,
            agent.AgentId,
            1));

        harness.Store.RestoreOrganizationLifecycle(snapshot);
        Assert.Equal(
            "active",
            harness.Store.GetOrganization(organization.OrganizationId)!.Status);
        Assert.Equal("active", harness.Store.GetAgent(
            organization.OrganizationId,
            agent.AgentId)!.Status);
        Assert.NotNull(harness.Store.GetAgentRevision(
            organization.OrganizationId,
            agent.AgentId,
            1));
        Assert.Equal(agent.AgentId, Authenticate(harness, created.Token)!.AgentId);

        Assert.Equal(
            "disabled",
            harness.Agents.DisableAgent(
                harness.Context,
                harness.Audit,
                organization.OrganizationId,
                agent.AgentId)!.Status);
        var disabledSnapshot = harness.Store.SnapshotOrganizationLifecycle(
            organization.OrganizationId);
        harness.Store.SetOrganizationStatus(organization.OrganizationId, "removed");
        Assert.Equal("revoked", harness.Store.GetAgent(
            organization.OrganizationId,
            agent.AgentId)!.Status);
        harness.Store.RestoreOrganizationLifecycle(disabledSnapshot);
        var restoredDisabled = harness.Store.GetAgent(
            organization.OrganizationId,
            agent.AgentId)!;
        Assert.Equal("disabled", restoredDisabled.Status);
        Assert.Null(Authenticate(harness, created.Token));
        Assert.Null(harness.Store.ListServiceIdentityTokens(agent.ServiceIdentityId)
            .Single(item => item.TokenId == created.TokenId).RevokedAt);
        Assert.Equal(
            "active",
            harness.Agents.EnableAgent(
                harness.Context,
                harness.Audit,
                organization.OrganizationId,
                agent.AgentId)!.Status);
        Assert.Equal(agent.AgentId, Authenticate(harness, created.Token)!.AgentId);

        var disabled = harness.Store.SetOrganizationStatus(
            organization.OrganizationId,
            "disabled");
        Assert.Equal("disabled", disabled!.Status);
        Assert.Null(Authenticate(harness, created.Token));
        Assert.NotNull(harness.Store.GetAgent(
            organization.OrganizationId,
            agent.AgentId));
        Assert.NotNull(harness.Store.GetAgentRevision(
            organization.OrganizationId,
            agent.AgentId,
            1));

        var local = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                OrganizationIds.LocalOrganization,
                "Local agent",
                null,
                "Local instructions",
                []));
        var runsDb = Path.Combine(harness.Data.Path, "runs.db");
        var projects = new ProjectStore(runsDb);
        var project = projects.Create("Reset project", null, null, UserIds.LocalOwner);
        _ = new WorkflowRunStore(runsDb);
        using (var connection = new SqliteConnection($"Data Source={runsDb}"))
        {
            connection.Open();
            using var run = connection.CreateCommand();
            run.CommandText = """
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    provider, model, inputs_json, error, created_at, updated_at,
                    project_id, package_hash, package_snapshot_path, out_path,
                    connections_json, initiated_by_user_id,
                    executing_service_identity_id, executing_agent_id,
                    executing_agent_name, executing_agent_instruction_revision,
                    executing_agent_instruction_sha256)
                VALUES ('run_agent_reset', 'pkg', '1.0.0', '/tmp/pkg', 'queued',
                    NULL, NULL, '{}', NULL, $now, $now, $project, NULL, NULL,
                    NULL, NULL, $initiator, $service, $agent, $agentName,
                    $agentRevision, $agentSha);
                """;
            run.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            run.Parameters.AddWithValue("$project", project.ProjectId);
            run.Parameters.AddWithValue("$initiator", UserIds.LocalOwner);
            run.Parameters.AddWithValue("$service", local.Agent.ServiceIdentityId);
            run.Parameters.AddWithValue("$agent", local.Agent.AgentId);
            run.Parameters.AddWithValue("$agentName", local.Agent.Name);
            run.Parameters.AddWithValue("$agentRevision", local.Agent.CurrentInstructionRevision);
            run.Parameters.AddWithValue("$agentSha", local.Agent.InstructionsSha256);
            run.ExecuteNonQuery();
            using var artifact = connection.CreateCommand();
            artifact.CommandText = """
                INSERT INTO run_artifacts (
                    run_id, step_id, attempt, artifact_id, media_type,
                    relative_path, byte_length, source, created_at, project_id, slot)
                VALUES ('run_agent_reset', 'step', 1, 'art', 'application/json',
                    'artifacts/art.json', 2, 'step', $now, $project, '');
                """;
            artifact.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            artifact.Parameters.AddWithValue("$project", project.ProjectId);
            artifact.ExecuteNonQuery();
        }

        harness.Store.ResetSecurity();
        Assert.Null(harness.Store.GetAgent(
            OrganizationIds.LocalOrganization,
            local.Agent.AgentId));
        Assert.Null(harness.Store.GetAgent(
            organization.OrganizationId,
            agent.AgentId));
        Assert.Empty(harness.Store.ListAgents(OrganizationIds.LocalOrganization));
        Assert.Empty(harness.Store.ListAgents(organization.OrganizationId));
        Assert.Null(harness.Store.GetAgentRevision(
            OrganizationIds.LocalOrganization,
            local.Agent.AgentId,
            1));
        Assert.Null(harness.Store.GetServiceIdentity(
            OrganizationIds.LocalOrganization,
            local.Agent.ServiceIdentityId));
        Assert.Empty(harness.Store.ListServiceIdentityTokens(local.Agent.ServiceIdentityId));
        Assert.Contains(
            harness.Store.ListOrganizations(),
            item => item.OrganizationId == OrganizationIds.LocalOrganization);
        Assert.NotNull(new ProjectStore(runsDb).Get(project.ProjectId));
        var reopenedRuns = new WorkflowRunStore(runsDb);
        var storedRun = reopenedRuns.GetRun("run_agent_reset");
        Assert.NotNull(storedRun);
        Assert.Equal(UserIds.LocalOwner, storedRun!.InitiatedByUserId);
        Assert.Equal(local.Agent.ServiceIdentityId, storedRun.ExecutingServiceIdentityId);
        Assert.Equal(local.Agent.AgentId, storedRun.ExecutingAgentId);
        Assert.Equal(local.Agent.Name, storedRun.ExecutingAgentName);
        Assert.Equal(
            local.Agent.CurrentInstructionRevision,
            storedRun.ExecutingAgentInstructionRevision);
        Assert.Equal(
            local.Agent.InstructionsSha256,
            storedRun.ExecutingAgentInstructionSha256);
        using (var connection = new SqliteConnection($"Data Source={runsDb}"))
        {
            connection.Open();
            using var artifacts = connection.CreateCommand();
            artifacts.CommandText =
                "SELECT COUNT(*) FROM run_artifacts WHERE run_id = 'run_agent_reset';";
            Assert.Equal(1L, Convert.ToInt64(artifacts.ExecuteScalar()));
        }

        var destructiveMethods = typeof(SecurityStore)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(method => method.Name)
            .Where(name => name.StartsWith("Delete", StringComparison.Ordinal)
                || name.StartsWith("Remove", StringComparison.Ordinal)
                || name.StartsWith("Reset", StringComparison.Ordinal))
            .ToArray();
        Assert.DoesNotContain(destructiveMethods, name =>
            name.Contains("Agent", StringComparison.Ordinal)
            || name.Contains("Revision", StringComparison.Ordinal));
        Assert.Contains("ResetSecurity", destructiveMethods);
    }

    [Fact]
    public void Audit_write_failure_rolls_back_agent_mutations_without_rewriting_history()
    {
        using var harness = new Harness();
        var created = harness.Agents.CreateAgent(
            harness.Context,
            harness.Audit,
            new AgentCreateCommand(
                harness.OrganizationId,
                "Rollback audit agent",
                null,
                "Original instructions",
                [RbacRoles.Viewer]));
        var auditFiles = Directory.GetFiles(harness.Data.Path, "audit.db*");
        foreach (var file in auditFiles)
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        try
        {
            static AuditUnavailableException ExpectAuditFailure(Action action)
            {
                var exception = Assert.Throws<AuditUnavailableException>(action);
                Assert.NotNull(exception.InnerException);
                return exception;
            }

            ExpectAuditFailure(() => harness.Agents.CreateAgent(
                harness.Context,
                harness.Audit,
                new AgentCreateCommand(
                    harness.OrganizationId,
                    "Uncommitted agent",
                    null,
                    "Uncommitted instructions",
                    [])));
            Assert.Single(harness.Agents.ListAgents(harness.OrganizationId));

            ExpectAuditFailure(() => harness.Agents.UpdateAgentInstructions(
                harness.Context,
                harness.Audit,
                harness.OrganizationId,
                created.Agent.AgentId,
                "Uncommitted instructions"));
            var current = harness.Store.GetAgent(
                harness.OrganizationId,
                created.Agent.AgentId)!;
            Assert.Equal(1, current.CurrentInstructionRevision);
            Assert.Equal("Original instructions", current.Instructions);
            var revisions = harness.Agents.ListAgentRevisions(
                harness.OrganizationId,
                created.Agent.AgentId);
            Assert.Equal("Original instructions", Assert.Single(revisions).Instructions);

            ExpectAuditFailure(() => harness.Agents.RotateAgentToken(
                harness.Context,
                harness.Audit,
                harness.OrganizationId,
                created.Agent.AgentId));
            var token = Assert.Single(
                harness.Store.ListServiceIdentityTokens(created.Agent.ServiceIdentityId));
            Assert.Equal(created.TokenId, token.TokenId);
            Assert.Null(token.RevokedAt);

            ExpectAuditFailure(() => harness.Agents.DisableAgent(
                harness.Context,
                harness.Audit,
                harness.OrganizationId,
                created.Agent.AgentId));
            Assert.Equal("active", harness.Store.GetAgent(
                harness.OrganizationId,
                created.Agent.AgentId)!.Status);

            ExpectAuditFailure(() => harness.Agents.RevokeAgent(
                harness.Context,
                harness.Audit,
                harness.OrganizationId,
                created.Agent.AgentId));
            Assert.Equal("active", harness.Store.GetAgent(
                harness.OrganizationId,
                created.Agent.AgentId)!.Status);
            Assert.Null(Assert.Single(
                harness.Store.ListServiceIdentityTokens(created.Agent.ServiceIdentityId)).RevokedAt);
        }
        finally
        {
            foreach (var file in auditFiles)
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }
    }

    private static AuthIdentity? Authenticate(Harness harness, string token)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + token;
        return harness.Security.Authenticate(context);
    }

    private static long CountRows(string databasePath, string table)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            Data = new TempDirectory();
            AppDb = Path.Combine(Data.Path, "app.db");
            Security = new SecurityService(
                SecurityMode.LocalOwner,
                Data.Path,
                "127.0.0.1",
                null,
                null,
                createCertificate: false);
            Store = Security.Store;
            Agents = new AgentService(Security);
            AuditStore = new AuditStore(Path.Combine(Data.Path, "audit.db"));
            AuditService = new AuditService(AuditStore);
            Audit = new AuditTrail(AuditService);
            Context = new DefaultHttpContext();
            Context.Items["storivara.identity"] = new AuthIdentity(
                "Owner",
                SecurityService.AllScopes,
                "owner",
                null,
                null,
                UserIds.LocalOwner,
                "Owner");
        }

        public TempDirectory Data { get; }

        public string AppDb { get; }

        public SecurityService Security { get; }

        public SecurityStore Store { get; }

        public AgentService Agents { get; }

        public AuditStore AuditStore { get; }

        public AuditService AuditService { get; }

        public AuditTrail Audit { get; }

        public DefaultHttpContext Context { get; }

        public string OrganizationId => OrganizationIds.LocalOrganization;

        public IReadOnlyList<AuditEventRecord> AuditEvents(string category) =>
            AuditService.Query(new AuditQuery(Category: category, Limit: 200)).Items;

        public void Dispose() => Data.Dispose();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-agent-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
