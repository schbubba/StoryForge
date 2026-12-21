using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;

namespace StoryForge.App.Security;

internal sealed record AgentCreateRequest(
    string? Name,
    string? Description,
    string? Instructions,
    string[]? Roles,
    string[]? Scopes,
    int? ExpiresInDays,
    string? TokenName);

internal sealed record AgentUpdateRequest(
    string? Name,
    string? Description,
    string? Instructions,
    string[]? Roles);

internal sealed record AgentRolesRequest(string[]? Roles);

internal sealed record AgentRotateRequest(
    string? TokenName,
    int? ExpiresInDays,
    string[]? Scopes);

internal static partial class RbacEndpoints
{
    private static void MapAgents(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        var agents = new AgentService(rbac.Store);

        app.MapGet(
            "/api/organizations/{organizationId}/agents",
            (string organizationId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                if (principal is null
                    || organization is null
                    || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                return Results.Ok(agents.ListAgents(organizationId)
                    .Select(agent => AgentDto(rbac, agent))
                    .ToArray());
            });

        app.MapPost(
            "/api/organizations/{organizationId}/agents",
            (string organizationId, AgentCreateRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    if (request.Scopes is not null)
                    {
                        _ = AgentTokenRules.Validate(request.Scopes);
                    }

                    var expiresAt = ResolveExpiry(request.ExpiresInDays);
                    var created = agents.CreateAgent(
                        context,
                        audit,
                        new AgentCreateCommand(
                            organizationId,
                            request.Name,
                            request.Description,
                            request.Instructions,
                            request.Roles ?? [],
                            expiresAt,
                            request.TokenName));
                    return Results.Created(
                        $"/api/organizations/{organizationId}/agents/{created.Agent.AgentId}",
                        new
                        {
                            agent = AgentDto(rbac, created.Agent),
                            token = AgentIssuedToken(
                                created.TokenId,
                                created.TokenPrefix,
                                created.Token,
                                created.Scopes,
                                created.ExpiresAt),
                        });
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (KeyNotFoundException)
                {
                    return OrganizationNotFound(organizationId);
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/agents/{agentId}",
            (string organizationId, string agentId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                var agent = agents.GetAgent(organizationId, agentId);
                return principal is null
                    || organization is null
                    || agent is null
                    || !rbac.CanSeeOrganization(principal, organizationId)
                    ? AgentNotFound(agentId)
                    : Results.Ok(AgentDto(rbac, agent));
            });

        app.MapPatch(
            "/api/organizations/{organizationId}/agents/{agentId}",
            (
                string organizationId,
                string agentId,
                AgentUpdateRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var previous = agents.GetAgent(organizationId, agentId);
                if (previous is null)
                {
                    return AgentNotFound(agentId);
                }

                string? name = null;
                var description = previous.Description;
                var descriptionProvided = request.Description is not null;
                try
                {
                    if (request.Name is not null)
                    {
                        name = AgentRules.NormalizeName(request.Name);
                    }

                    if (descriptionProvided)
                    {
                        description = AgentRules.NormalizeDescription(request.Description);
                    }

                    if (request.Instructions is not null)
                    {
                        _ = AgentInstructions.Normalize(request.Instructions);
                    }

                    if (request.Roles is not null)
                    {
                        _ = AgentRules.NormalizeRoles(request.Roles);
                    }
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                if (string.Equals(previous.Status, "revoked", StringComparison.Ordinal))
                {
                    return Results.Conflict(new { error = "A revoked agent cannot be updated." });
                }

                try
                {
                    var result = agents.UpdateAgent(
                        context,
                        audit,
                        organizationId,
                        agentId,
                        request.Name is not null || descriptionProvided,
                        name ?? previous.Name,
                        description,
                        request.Instructions is not null,
                        request.Instructions,
                        request.Roles is not null,
                        request.Roles);
                    return result is null
                        ? AgentNotFound(agentId)
                        : Results.Ok(AgentDto(rbac, result.Agent));
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
            });

        app.MapPut(
            "/api/organizations/{organizationId}/agents/{agentId}/roles",
            (
                string organizationId,
                string agentId,
                AgentRolesRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (request.Roles is null)
                {
                    return Results.BadRequest(new { error = "roles is required." });
                }

                var previous = agents.GetAgent(organizationId, agentId);
                if (previous is null)
                {
                    return AgentNotFound(agentId);
                }

                try
                {
                    _ = AgentRules.NormalizeRoles(request.Roles);
                    if (agents.SetAgentOrganizationRoles(
                            context,
                            audit,
                            organizationId,
                            agentId,
                            request.Roles) is null)
                    {
                        return AgentNotFound(agentId);
                    }
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }

                var updated = agents.GetAgent(organizationId, agentId);
                return updated is null
                    ? AgentNotFound(agentId)
                    : Results.Ok(AgentDto(rbac, updated));
            });

        app.MapPost(
            "/api/organizations/{organizationId}/agents/{agentId}/disable",
            (string organizationId, string agentId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var agent = agents.DisableAgent(context, audit, organizationId, agentId);
                    return agent is null
                        ? AgentNotFound(agentId)
                        : Results.Ok(AgentDto(rbac, agent));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/agents/{agentId}/enable",
            (string organizationId, string agentId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var agent = agents.EnableAgent(context, audit, organizationId, agentId);
                    return agent is null
                        ? AgentNotFound(agentId)
                        : Results.Ok(AgentDto(rbac, agent));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/agents/{agentId}/revoke",
            (string organizationId, string agentId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var agent = agents.RevokeAgent(context, audit, organizationId, agentId);
                    return agent is null
                        ? AgentNotFound(agentId)
                        : Results.Ok(AgentDto(rbac, agent));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/agents/{agentId}/rotate",
            (
                string organizationId,
                string agentId,
                AgentRotateRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    if (request.Scopes is not null)
                    {
                        _ = AgentTokenRules.Validate(request.Scopes);
                    }

                    var expiresAt = ResolveExpiry(request.ExpiresInDays);
                    var rotated = agents.RotateAgentToken(
                        context,
                        audit,
                        organizationId,
                        agentId,
                        expiresAt,
                        request.TokenName);
                    return rotated is null
                        ? AgentNotFound(agentId)
                        : Results.Ok(new
                        {
                            agentId = rotated.AgentId,
                            serviceIdentityId = rotated.ServiceIdentityId,
                            token = AgentIssuedToken(
                                rotated.TokenId,
                                rotated.Prefix,
                                rotated.Token,
                                rotated.Scopes,
                                rotated.ExpiresAt),
                        });
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (KeyNotFoundException)
                {
                    return AgentNotFound(agentId);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/agents/{agentId}/revisions/{revision:int}",
            (string organizationId, string agentId, int revision, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                if (principal is null
                    || organization is null
                    || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                var record = agents.GetAgentRevision(organizationId, agentId, revision);
                return record is null
                    ? Results.NotFound(new
                    {
                        error = $"Revision '{revision}' was not found for agent '{agentId}'.",
                    })
                    : Results.Ok(new
                    {
                        agentId = record.AgentId,
                        revision = record.Revision,
                        instructions = record.Instructions,
                        instructionsSha256 = record.InstructionsSha256,
                        createdByUserId = record.CreatedByUserId,
                        createdAt = record.CreatedAt,
                    });
            });

        app.MapGet(
            "/api/agents/me",
            (HttpContext context) =>
            {
                var identity = RbacEndpointSupport.Identity(context);
                var principal = RbacEndpointSupport.Principal(context);
                if (identity is null
                    || principal is null
                    || !rbac.IsAgentLinked(principal)
                    || string.IsNullOrWhiteSpace(identity.AgentId))
                {
                    return Results.NotFound(new { error = "Agent was not found." });
                }

                var agent = rbac.Store.GetAgentByServiceIdentityId(principal.Id);
                if (agent is null
                    || !string.Equals(agent.AgentId, identity.AgentId, StringComparison.Ordinal))
                {
                    return Results.NotFound(new { error = "Agent was not found." });
                }

                return Results.Ok(AgentDto(rbac, agent));
            })
            .WithMetadata(new RequiredScope("read"));
    }

    private static object AgentDto(RbacService rbac, AgentRecord agent) =>
        new
        {
            agentId = agent.AgentId,
            organizationId = agent.OrganizationId,
            serviceIdentityId = agent.ServiceIdentityId,
            name = agent.Name,
            description = agent.Description,
            status = agent.Status,
            createdByUserId = agent.CreatedByUserId,
            createdAt = agent.CreatedAt,
            updatedAt = agent.UpdatedAt,
            organizationRoles = agent.OrganizationRoles,
            projectRoles = rbac.Store
                .GetAllActiveAssignmentsForPrincipal(
                    RbacPrincipal.ServiceType,
                    agent.ServiceIdentityId)
                .Where(assignment =>
                    string.Equals(assignment.ScopeType, "project", StringComparison.Ordinal)
                    && string.Equals(
                        assignment.OrganizationId,
                        agent.OrganizationId,
                        StringComparison.Ordinal))
                .GroupBy(assignment => assignment.ScopeId, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new
                {
                    projectId = group.Key,
                    roles = group.Select(assignment => assignment.RoleId)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(role => role, StringComparer.Ordinal)
                        .ToArray(),
                })
                .ToArray(),
            instructions = agent.Instructions,
            currentInstructionRevision = agent.CurrentInstructionRevision,
            instructionsSha256 = agent.InstructionsSha256,
            tokens = rbac.Store.ListServiceIdentityTokens(agent.ServiceIdentityId)
                .Select(token => new
                {
                    tokenId = token.TokenId,
                    name = token.Name,
                    prefix = token.Prefix,
                    scopes = token.Scopes,
                    createdAt = token.CreatedAt,
                    expiresAt = token.ExpiresAt,
                    lastUsedAt = token.LastUsedAt,
                    revokedAt = token.RevokedAt,
                })
                .ToArray(),
        };

    private static object AgentIssuedToken(
        string tokenId,
        string tokenPrefix,
        string token,
        string[] scopes,
        DateTimeOffset? expiresAt) =>
        new
        {
            tokenId,
            tokenPrefix,
            token,
            scopes,
            expiresAt,
        };

    private static IResult AgentNotFound(string agentId) =>
        Results.NotFound(new { error = $"Agent '{agentId}' was not found." });
}
