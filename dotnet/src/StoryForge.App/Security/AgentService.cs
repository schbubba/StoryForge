using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;

namespace StoryForge.App.Security;

/// <summary>
/// Domain operations for organization agents. Every mutation records an audit
/// event and supplies a rollback action that removes only the new row.
/// </summary>
internal sealed class AgentService
{
    private readonly SecurityStore _store;

    public AgentService(SecurityService security)
        : this(security.Store)
    {
    }

    public AgentService(SecurityStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public SecurityStore Store => _store;

    public AgentRecord? GetAgent(string organizationId, string agentId) =>
        _store.GetAgent(organizationId, agentId);

    public IReadOnlyList<AgentRecord> ListAgents(string organizationId) =>
        _store.ListAgents(organizationId);

    public AgentRevisionRecord? GetAgentRevision(
        string organizationId,
        string agentId,
        int revision) =>
        _store.GetAgentRevision(organizationId, agentId, revision);

    public IReadOnlyList<AgentRevisionRecord> ListAgentRevisions(
        string organizationId,
        string agentId) =>
        _store.ListAgentRevisions(organizationId, agentId);

    public CreatedAgent CreateAgent(
        HttpContext context,
        AuditTrail? audit,
        AgentCreateCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var trail = RequireAudit(audit);
        var expiresAt = command.TokenExpiresAt ?? DateTimeOffset.UtcNow.AddDays(90);
        var token = ServiceTokenFactory.NewServiceToken();
        var tokenId = "st_" + Guid.NewGuid().ToString("N");
        var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
        var agent = _store.CreateAgent(
            command.OrganizationId,
            command.Name ?? string.Empty,
            command.Description,
            command.Instructions,
            command.OrganizationRoles,
            actor,
            tokenId,
            command.TokenName,
            token.Prefix,
            token.Hash,
            AgentTokenRules.FixedScopes,
            expiresAt);
        AuditEndpointSupport.Record(
            context,
            trail,
            "agent.created",
            "agents",
            "create",
            "success",
            "info",
            "agent",
            agent.AgentId,
            new
            {
                organizationId = agent.OrganizationId,
                name = agent.Name,
                description = agent.Description,
                roles = agent.OrganizationRoles,
                scopes = AgentTokenRules.FixedScopes,
                tokenId,
                tokenPrefix = token.Prefix,
                expiresAt,
                revision = agent.CurrentInstructionRevision,
                instructionsSha256 = agent.InstructionsSha256,
            },
            rollback: () => _store.DeleteServiceIdentityForRollback(agent.ServiceIdentityId));
        return new CreatedAgent(
            agent,
            tokenId,
            token.Prefix,
            token.Raw,
            AgentTokenRules.FixedScopes.ToArray(),
            expiresAt);
    }

    public AgentRecord? UpdateAgentDetails(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        string? name,
        string? description)
    {
        var trail = RequireAudit(audit);
        var previous = _store.GetAgent(organizationId, agentId);
        if (previous is null)
        {
            return null;
        }

        var updated = _store.UpdateAgentDetails(
            organizationId,
            agentId,
            name ?? string.Empty,
            description);
        if (updated is null)
        {
            return null;
        }

        AuditEndpointSupport.Record(
            context,
            trail,
            "agent.updated",
            "agents",
            "update",
            "success",
            "info",
            "agent",
            agentId,
            new
            {
                organizationId,
                name = updated.Name,
                description = updated.Description,
                revision = updated.CurrentInstructionRevision,
                instructionsSha256 = updated.InstructionsSha256,
            },
            rollback: () => _store.UpdateAgentDetails(
                organizationId,
                agentId,
                previous.Name,
                previous.Description));
        return updated;
    }

    public AgentInstructionsUpdateResult? UpdateAgentInstructions(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        string? instructions)
    {
        var trail = RequireAudit(audit);
        var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
        var result = _store.UpdateAgentInstructions(
            organizationId,
            agentId,
            instructions,
            actor);
        if (result is null)
        {
            return null;
        }

        if (result.Changed && result.NewRevision is { } revision)
        {
            AuditEndpointSupport.Record(
                context,
                trail,
                "agent.instructions.updated",
                "agents",
                "update_instructions",
                "success",
                "info",
                "agent",
                agentId,
                new
                {
                    organizationId,
                    revision = revision.Revision,
                    instructionsSha256 = revision.InstructionsSha256,
                },
                rollback: () => _store.RollbackAgentRevision(
                    organizationId,
                    agentId,
                    revision.Revision,
                    result.PreviousRevision));
        }

        return result;
    }

    public AgentUpdateResult? UpdateAgent(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        bool updateDetails,
        string? name,
        string? description,
        bool updateInstructions,
        string? instructions,
        bool updateRoles,
        IReadOnlyList<string>? roles)
    {
        var trail = RequireAudit(audit);
        var previous = _store.GetAgent(organizationId, agentId);
        if (previous is null)
        {
            return null;
        }

        var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
        var result = _store.UpdateAgent(
            organizationId,
            agentId,
            updateDetails,
            name,
            description,
            updateInstructions,
            instructions,
            updateRoles,
            roles,
            actor);
        if (result is null)
        {
            return null;
        }

        void Rollback()
        {
            if (result.RolesChanged)
            {
                _store.SetAgentOrganizationRoles(
                    organizationId,
                    agentId,
                    previous.OrganizationRoles,
                    actor);
            }

            if (result.InstructionsChanged && result.NewRevision is { } revision)
            {
                _store.RollbackAgentRevision(
                    organizationId,
                    agentId,
                    revision.Revision,
                    result.PreviousRevision);
            }

            if (result.DetailsChanged)
            {
                _store.UpdateAgentDetails(
                    organizationId,
                    agentId,
                    previous.Name,
                    previous.Description);
            }
        }

        if (result.DetailsChanged)
        {
            AuditEndpointSupport.Record(
                context,
                trail,
                "agent.updated",
                "agents",
                "update",
                "success",
                "info",
                "agent",
                agentId,
                new
                {
                    organizationId,
                    name = result.Agent.Name,
                    description = result.Agent.Description,
                    revision = result.Agent.CurrentInstructionRevision,
                    instructionsSha256 = result.Agent.InstructionsSha256,
                },
                rollback: Rollback);
        }

        if (result.InstructionsChanged && result.NewRevision is { } changedRevision)
        {
            AuditEndpointSupport.Record(
                context,
                trail,
                "agent.instructions.updated",
                "agents",
                "update_instructions",
                "success",
                "info",
                "agent",
                agentId,
                new
                {
                    organizationId,
                    revision = changedRevision.Revision,
                    instructionsSha256 = changedRevision.InstructionsSha256,
                },
                rollback: Rollback);
        }

        if (result.RolesChanged)
        {
            AuditEndpointSupport.Record(
                context,
                trail,
                "agent.roles.updated",
                "agents",
                "update_roles",
                "success",
                "info",
                "agent",
                agentId,
                new
                {
                    organizationId,
                    roles = result.Agent.OrganizationRoles,
                    revision = result.Agent.CurrentInstructionRevision,
                    instructionsSha256 = result.Agent.InstructionsSha256,
                },
                rollback: Rollback);
        }

        return result;
    }

    public AgentRecord? SetAgentOrganizationRoles(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        IReadOnlyList<string>? roles)
    {
        var trail = RequireAudit(audit);
        var previous = _store.GetAgent(organizationId, agentId);
        if (previous is null)
        {
            return null;
        }

        var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
        var updated = _store.SetAgentOrganizationRoles(
            organizationId,
            agentId,
            roles ?? [],
            actor);
        if (updated is null)
        {
            return null;
        }

        AuditEndpointSupport.Record(
            context,
            trail,
            "agent.roles.updated",
            "agents",
            "update_roles",
            "success",
            "info",
            "agent",
            agentId,
            new
            {
                organizationId,
                roles = updated.OrganizationRoles,
                revision = updated.CurrentInstructionRevision,
                instructionsSha256 = updated.InstructionsSha256,
            },
            rollback: () => _store.SetAgentOrganizationRoles(
                organizationId,
                agentId,
                previous.OrganizationRoles,
                actor));
        return updated;
    }

    public AgentRecord? DisableAgent(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId) =>
        ChangeAgentStatus(
            context,
            audit,
            organizationId,
            agentId,
            "disabled",
            "agent.disabled",
            "disable",
            "info");

    public AgentRecord? EnableAgent(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId) =>
        ChangeAgentStatus(
            context,
            audit,
            organizationId,
            agentId,
            "active",
            "agent.enabled",
            "enable",
            "info");

    public AgentRecord? RevokeAgent(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId) =>
        ChangeAgentStatus(
            context,
            audit,
            organizationId,
            agentId,
            "revoked",
            "agent.revoked",
            "revoke",
            "warning");

    public CreatedAgentToken? RotateAgentToken(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        DateTimeOffset? expiresAt = null,
        string? tokenName = null)
    {
        var trail = RequireAudit(audit);
        var agent = _store.GetAgent(organizationId, agentId);
        if (agent is null)
        {
            return null;
        }

        var previousActiveTokenIds = _store.ListServiceIdentityTokens(agent.ServiceIdentityId)
            .Where(token => token.RevokedAt is null)
            .Select(token => token.TokenId)
            .ToArray();
        var token = ServiceTokenFactory.NewServiceToken();
        var tokenId = "st_" + Guid.NewGuid().ToString("N");
        var expiry = expiresAt ?? DateTimeOffset.UtcNow.AddDays(90);
        var name = string.IsNullOrWhiteSpace(tokenName) ? agent.Name : tokenName.Trim();
        var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
        var created = _store.CreateServiceIdentityToken(
            organizationId,
            agent.ServiceIdentityId,
            tokenId,
            name,
            token.Prefix,
            token.Hash,
            AgentTokenRules.FixedScopes.ToArray(),
            actor,
            expiry,
            revokeExisting: true);
        AuditEndpointSupport.Record(
            context,
            trail,
            "agent.token.rotated",
            "agents",
            "rotate_token",
            "success",
            "warning",
            "agent",
            agentId,
            new
            {
                organizationId,
                tokenId,
                tokenPrefix = token.Prefix,
                scopes = created.Scopes,
                expiresAt = expiry,
                revokedTokenCount = previousActiveTokenIds.Length,
                revision = agent.CurrentInstructionRevision,
                instructionsSha256 = agent.InstructionsSha256,
            },
            rollback: () =>
            {
                _store.DeleteServiceTokenForRollback(created.TokenId);
                foreach (var oldTokenId in previousActiveTokenIds)
                {
                    _store.RestoreServiceIdentityToken(oldTokenId);
                }
            });
        return new CreatedAgentToken(
            agent.AgentId,
            agent.ServiceIdentityId,
            created.TokenId,
            created.Name,
            created.Prefix,
            token.Raw,
            created.Scopes,
            created.ExpiresAt,
            created.CreatedAt);
    }

    private AgentRecord? ChangeAgentStatus(
        HttpContext context,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        string targetStatus,
        string eventType,
        string action,
        string severity)
    {
        var trail = RequireAudit(audit);
        var change = _store.ChangeAgentStatus(organizationId, agentId, targetStatus);
        if (change is null)
        {
            return null;
        }

        if (change.Changed)
        {
            AuditEndpointSupport.Record(
                context,
                trail,
                eventType,
                "agents",
                action,
                "success",
                severity,
                "agent",
                agentId,
                new
                {
                    organizationId,
                    status = change.Agent.Status,
                    revokedTokenCount = change.RevokedTokenIds.Count,
                    revision = change.Agent.CurrentInstructionRevision,
                    instructionsSha256 = change.Agent.InstructionsSha256,
                },
                rollback: () =>
                {
                    _store.RestoreServiceIdentityStatus(
                        organizationId,
                        change.Agent.ServiceIdentityId,
                        change.PreviousStatus,
                        null);
                    foreach (var tokenId in change.RevokedTokenIds)
                    {
                        _store.RestoreServiceIdentityToken(tokenId);
                    }
                });
        }

        return change.Agent;
    }

    private static AuditTrail RequireAudit(AuditTrail? audit)
    {
        if (audit is null)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        audit.RequireAvailable();
        return audit;
    }

}
