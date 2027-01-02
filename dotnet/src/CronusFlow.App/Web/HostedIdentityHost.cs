using System.Text;
using CronusFlow.App.Security;
using CronusFlow.Identity;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace CronusFlow.App.Web;

public sealed record HostedSupportConsentResponse(
    string GrantId,
    string AccountId,
    string? AccountLabel,
    string? OrganizationId,
    string? OrganizationLabel,
    string Scope,
    string Reason,
    string State,
    DateTimeOffset? ExpiresAt);

public sealed record HostedSupportConsentDecisionRequest(bool Approve, string? Reason = null);

public sealed record HostedSupportSessionIssueRequest(string GrantId);

public sealed record HostedSupportSessionRevokeRequest(string SessionId);

public sealed record HostedInvitationCreateRequest(
    string AccountId,
    string? OrganizationId,
    string Email,
    string Role,
    string? ConsentReference = null,
    int? LifetimeDays = null);

public sealed record HostedTenantResolveRequest(
    string AccountId,
    string OrganizationId,
    string? JobId = null);

public sealed record HostedCredentialCreateRequestDto(
    string Kind,
    string AccountId,
    string OrganizationId,
    string Name,
    string[]? Scopes = null,
    DateTimeOffset? ExpiresAt = null,
    string? ServiceIdentityId = null,
    string? AgentId = null);

public sealed record HostedCredentialValidateRequest(
    string RouteKind,
    string? TargetAccountId = null,
    string? TargetOrganizationId = null,
    string? RequiredPermission = null);

/// <summary>
/// Host-composed hosted identity routes and services. Network mode and explicit
/// enablement are required before this type is created. Hosted cookies and
/// routes stay separate from self-hosted login, session and RBAC paths.
/// </summary>
internal sealed class HostedIdentityHost
{
    public const string BypassKey = "storivara.hosted_identity";

    public const string CustomerSessionCookie = "sf_hosted_session";
    public const string CustomerCsrfCookie = "sf_hosted_csrf";
    public const string OperatorSessionCookie = "sf_hosted_operator_session";
    public const string OperatorCsrfCookie = "sf_hosted_operator_csrf";

    public const string VerifiedContextKey = "cronusflow.hosted_tenant_verified";

    private readonly IPlatformClock _clock;
    private readonly IHostedAuditSink _audit;
    private readonly HostedSessionStore _sessions;
    private readonly PlatformControlPlane _plane;
    private readonly HostedCustomerAuthService _customerAuth;
    private readonly HostedOperatorAuthService _operatorAuth;
    private readonly HostedMembershipService _memberships;
    private readonly TenantResolutionService _tenantResolution;
    private readonly HostedAuthorizationService _authorization;
    private readonly HostedCredentialService _credentials;
    private readonly HostedSupportSessionService _supportSessions;
    private readonly HostedOidcProviderConfig _customerConfig;
    private readonly HostedOidcProviderConfig _operatorConfig;

    private HostedIdentityHost(
        IPlatformClock clock,
        IHostedAuditSink audit,
        HostedSessionStore sessions,
        PlatformControlPlane plane,
        HostedCustomerAuthService customerAuth,
        HostedOperatorAuthService operatorAuth,
        HostedMembershipService memberships,
        TenantResolutionService tenantResolution,
        HostedAuthorizationService authorization,
        HostedCredentialService credentials,
        HostedSupportSessionService supportSessions,
        HostedOidcProviderConfig customerConfig,
        HostedOidcProviderConfig operatorConfig)
    {
        _clock = clock;
        _audit = audit;
        _sessions = sessions;
        _plane = plane;
        _customerAuth = customerAuth;
        _operatorAuth = operatorAuth;
        _memberships = memberships;
        _tenantResolution = tenantResolution;
        _authorization = authorization;
        _credentials = credentials;
        _supportSessions = supportSessions;
        _customerConfig = customerConfig;
        _operatorConfig = operatorConfig;
    }

    public static async Task<HostedIdentityHost> CreateAsync(
        WebCommandOptions hostOptions,
        IHostedOrganizationRoleResolver? fallbackOrganizationRoles = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hostOptions);
        var options = hostOptions.HostedIdentity;
        options.Validate();
        if (!options.Enabled)
        {
            throw new InvalidOperationException("Hosted identity is not enabled.");
        }

        var clock = options.Clock ?? new SystemPlatformClock();
        var hostedDataDirectory = Path.IsPathRooted(options.DataDirectory)
            ? options.DataDirectory
            : Path.Combine(hostOptions.DataDirectory, options.DataDirectory);
        var startup = await PlatformHostedStartup.InitializeAsync(
                hostedDataDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        HostPermissions.RestrictDirectory(startup.DataDirectory);
        HostPermissions.RestrictFile(startup.DatabasePath);

        var plane = new PlatformControlPlane(startup.DatabasePath, clock: clock);
        HostPermissions.RestrictFile(startup.DatabasePath);
        var sessionPath = Path.IsPathRooted(options.SessionDatabasePath)
            ? options.SessionDatabasePath
            : Path.Combine(startup.DataDirectory, options.SessionDatabasePath);
        var sessions = new HostedSessionStore(sessionPath, clock);
        await sessions.InitializeAsync(cancellationToken).ConfigureAwait(false);
        HostPermissions.RestrictFile(sessions.DatabasePath);

        var auditSink = new PlatformHostedAuditSink(plane.Store);
        var customerConfig = options.ResolveCustomerConfig();
        var operatorConfig = options.ResolveOperatorConfig();
        var transport = options.OidcTransport
            ?? new HttpClientOidcTransport(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
        var oidc = new OidcClient(transport, clock);
        var limiter = new HostedAuthRateLimiter(clock, options.Protection);
        var mfaPolicy = new HostedMfaPolicy(clock);
        var organizationRoles = options.OrganizationRoleResolver ?? fallbackOrganizationRoles;
        var memberships = new HostedMembershipService(
            plane.Accounts,
            clock,
            auditSink,
            organizationRoles);
        var customerAuth = new HostedCustomerAuthService(
            oidc,
            sessions,
            customerConfig,
            clock,
            memberships,
            mfaPolicy,
            rateLimiter: limiter,
            auditSink: auditSink);
        var operatorAuth = new HostedOperatorAuthService(
            oidc,
            sessions,
            operatorConfig,
            plane.Store,
            clock,
            mfaPolicy,
            rateLimiter: limiter);
        var tenantResolution = new TenantResolutionService(plane.Accounts, clock, auditSink);
        var authorization = new HostedAuthorizationService();
        var credentials = new HostedCredentialService(authorization, clock, auditSink);
        var supportSessions = new HostedSupportSessionService(plane.Store, plane.Store, clock);

        return new HostedIdentityHost(
            clock,
            auditSink,
            sessions,
            plane,
            customerAuth,
            operatorAuth,
            memberships,
            tenantResolution,
            authorization,
            credentials,
            supportSessions,
            customerConfig,
            operatorConfig);
    }

    public static bool IsBypassed(HttpContext context) =>
        context.Items.ContainsKey(BypassKey);

    public static bool HasCustomerSession(HttpContext context) =>
        !string.IsNullOrWhiteSpace(context.Request.Cookies[CustomerSessionCookie]);

    public static bool HasVerifiedTenantContext(HttpContext context) =>
        context.Items.ContainsKey(VerifiedContextKey);

    public static AuthIdentity? TryGetVerifiedIdentity(HttpContext context) =>
        HasVerifiedTenantContext(context)
        && context.Items["storivara.identity"] is AuthIdentity identity
            ? identity
            : null;

    /// <summary>Active account-to-organization links for hosted usage and file jobs.</summary>
    public async Task<IReadOnlyList<(string AccountId, string OrganizationId)>> ListActiveTenantMappingsAsync(
        CancellationToken cancellationToken = default)
    {
        var links = await _plane.Store
            .ListActiveOrganizationLinksAsync(cancellationToken)
            .ConfigureAwait(false);
        return links
            .Select(link => (link.AccountId, link.OrganizationId))
            .ToArray();
    }

    /// <summary>The active account for one hosted organization, or null when unlinked.</summary>
    public string? FindActiveAccountIdForOrganization(string organizationId) =>
        _plane.Store.FindActiveAccountIdForOrganization(organizationId);

    /// <summary>Every linked account for one hosted organization, for tenant object purge.</summary>
    public IReadOnlyList<string> ListAccountIdsForOrganization(string organizationId) =>
        _plane.Store.ListAccountIdsForOrganization(organizationId);

    /// <summary>
    /// Resolves an explicit tenant context from the verified hosted customer
    /// session and its active account membership. Requested account and
    /// organization values are selectors only: stored membership and active
    /// account+organization links must confirm them.
    /// </summary>
    public async Task<TenantContext> ResolveCustomerTenantAsync(
        HttpContext context,
        string? requestedAccountId,
        string? requestedOrganizationId,
        bool requireCsrf,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (session, me) = await RequireCustomerMeAsync(
                context,
                requireCsrf,
                cancellationToken)
            .ConfigureAwait(false);
        var memberships = me.AccountMemberships ?? [];
        var membership = !string.IsNullOrWhiteSpace(requestedAccountId)
            ? memberships.FirstOrDefault(item =>
                string.Equals(item.AccountId, requestedAccountId, StringComparison.Ordinal))
            : memberships.FirstOrDefault(item => (item.Organizations?.Count ?? 0) > 0)
                ?? memberships.FirstOrDefault();
        if (membership is null)
        {
            await RecordHostedDenialAsync(
                    "hosted.tenant.resolve.denied",
                    requestedAccountId,
                    requestedOrganizationId,
                    HostedIdentityErrorCodes.TenantForbidden,
                    targetId: requestedAccountId,
                    actorId: session.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantForbidden,
                403,
                "An active membership in this customer account is required.");
        }

        var organizations = membership.Organizations ?? [];
        var organizationId = !string.IsNullOrWhiteSpace(requestedOrganizationId)
            ? requestedOrganizationId
            : organizations.FirstOrDefault(item =>
                    string.Equals(item.OrganizationId, me.ActiveOrganizationId, StringComparison.Ordinal))
                ?.OrganizationId
                ?? organizations.FirstOrDefault(item => item.IsActive)?.OrganizationId
                ?? organizations.FirstOrDefault()?.OrganizationId;
        var organization = string.IsNullOrWhiteSpace(organizationId)
            ? null
            : organizations.FirstOrDefault(item =>
                string.Equals(item.OrganizationId, organizationId, StringComparison.Ordinal));
        if (organization is null)
        {
            await RecordHostedDenialAsync(
                    "hosted.tenant.resolve.denied",
                    membership.AccountId,
                    requestedOrganizationId,
                    HostedIdentityErrorCodes.TenantNotFound,
                    targetId: requestedOrganizationId,
                    actorId: session.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantNotFound,
                404,
                "The customer account or organization was not found.");
        }

        var principal = BuildCustomerPrincipal(me, membership, organization);
        _authorization.Require(
            principal,
            HostedRouteKinds.AccountMetadata,
            membership.AccountId,
            organization.OrganizationId,
            "account.read");
        return await _tenantResolution.ResolveAsync(
                new TenantResolutionRequest
                {
                    AccountId = membership.AccountId,
                    OrganizationId = organization.OrganizationId,
                    PrincipalId = session.UserId,
                    AccountMemberId = membership.MemberId,
                    RequestId = context.TraceIdentifier,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public void UseMiddleware(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (path.StartsWith("/api/auth/hosted/", StringComparison.OrdinalIgnoreCase))
            {
                context.Items[BypassKey] = true;
                await next(context).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/auth/me", StringComparison.OrdinalIgnoreCase)
                && HttpMethods.IsGet(context.Request.Method)
                && string.IsNullOrWhiteSpace(context.Request.Headers.Authorization))
            {
                if (HasAnyHostedCookie(context))
                {
                    context.Items[BypassKey] = true;
                    await next(context).ConfigureAwait(false);
                    return;
                }

                if (!context.Request.Cookies.ContainsKey(SecurityService.SessionCookie))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "Hosted sign-in is required.",
                        code = "hosted_auth_required",
                    }).ConfigureAwait(false);
                    return;
                }
            }

            await next(context).ConfigureAwait(false);
        });
    }

    public void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/api/auth/hosted/config", () => Results.Ok(new
        {
            enabled = true,
            customer = new
            {
                issuer = _customerConfig.Issuer,
                authority = _customerConfig.Authority,
            },
            operatorPlane = new
            {
                issuer = _operatorConfig.Issuer,
                authority = _operatorConfig.Authority,
            },
        }));

        app.MapGet(
            "/api/auth/hosted/customer/login",
            (HttpContext context, CancellationToken cancellationToken) =>
                BeginLoginAsync(context, IdentityPlanes.Customer, cancellationToken));
        app.MapGet(
            "/api/auth/hosted/operator/login",
            (HttpContext context, CancellationToken cancellationToken) =>
                BeginLoginAsync(context, IdentityPlanes.Operator, cancellationToken));
        app.MapGet(
            "/api/auth/hosted/customer/callback",
            (HttpContext context, CancellationToken cancellationToken) =>
                CompleteLoginAsync(context, IdentityPlanes.Customer, cancellationToken));
        app.MapGet(
            "/api/auth/hosted/operator/callback",
            (HttpContext context, CancellationToken cancellationToken) =>
                CompleteLoginAsync(context, IdentityPlanes.Operator, cancellationToken));
        app.MapPost(
            "/api/auth/hosted/customer/logout",
            (HttpContext context, CancellationToken cancellationToken) =>
                LogoutAsync(context, IdentityPlanes.Customer, cancellationToken));
        app.MapPost(
            "/api/auth/hosted/operator/logout",
            (HttpContext context, CancellationToken cancellationToken) =>
                LogoutAsync(context, IdentityPlanes.Operator, cancellationToken));

        app.MapGet(
            "/api/auth/hosted/support-consent/{grantId}",
            async (string grantId, HttpContext context, CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: false,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var grant = await LoadSupportGrantAsync(
                            grantId,
                            access.Me,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var membership = await RequireSupportAccountOwnerAsync(
                            access.Me,
                            grant,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(BuildSupportConsent(grant, membership, access.Session.UserId));
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapPost(
            "/api/auth/hosted/support-consent/{grantId}/decision",
            async (
                string grantId,
                HostedSupportConsentDecisionRequest request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var existing = await LoadSupportGrantAsync(
                            grantId,
                            access.Me,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var membership = await RequireSupportAccountOwnerAsync(
                            access.Me,
                            existing,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var updated = await _plane.Support.RecordCustomerDecisionAsync(
                            grantId,
                            access.Session.UserId,
                            request.Approve,
                            request.Reason,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(BuildSupportConsent(updated, membership, access.Session.UserId));
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });

        app.MapPost(
            "/api/auth/hosted/support/sessions/issue",
            async (
                HostedSupportSessionIssueRequest request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireOperatorMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var issued = await _supportSessions.IssueAsync(
                            access.Me.UserId,
                            request.GrantId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Json(new { token = issued.Token, session = issued.Session },
                        statusCode: StatusCodes.Status201Created);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapPost(
            "/api/auth/hosted/support/sessions/revoke",
            async (
                HostedSupportSessionRevokeRequest request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireOperatorMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var revoked = await _supportSessions.RevokeAsync(
                            request.SessionId,
                            access.Me.UserId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new { session = revoked });
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });

        app.MapPost(
            "/api/auth/hosted/invitations",
            async (
                HostedInvitationCreateRequest request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var membership = await RequireMembershipAsync(
                            access.Me,
                            request.AccountId,
                            request.OrganizationId,
                            cancellationToken,
                            HostedAccountRoleNames.AccountOwner,
                            HostedAccountRoleNames.AccountAdmin)
                        .ConfigureAwait(false);
                    var created = await _memberships.CreateInvitationAsync(
                            new CreateHostedInvitationRequest
                            {
                                AccountId = request.AccountId,
                                OrganizationId = request.OrganizationId,
                                Email = request.Email,
                                Role = request.Role,
                                InvitedByMemberId = membership.MemberId,
                                ConsentReference = request.ConsentReference,
                                Lifetime = request.LifetimeDays is null
                                    ? null
                                    : TimeSpan.FromDays(request.LifetimeDays.Value),
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Json(created,
                        statusCode: created.Created
                            ? StatusCodes.Status201Created
                            : StatusCodes.Status200OK);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapGet(
            "/api/auth/hosted/invitations",
            async (string accountId, HttpContext context, CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: false,
                            cancellationToken)
                        .ConfigureAwait(false);
                    _ = await RequireMembershipAsync(
                            access.Me,
                            accountId,
                            organizationId: null,
                            cancellationToken,
                            HostedAccountRoleNames.AccountOwner,
                            HostedAccountRoleNames.AccountAdmin)
                        .ConfigureAwait(false);
                    var invitations = await _memberships
                        .ListInvitationsAsync(accountId, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(invitations);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapPost(
            "/api/auth/hosted/invitations/{token}/accept",
            async (string token, HttpContext context, CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var claims = new HostedUserClaims(
                        access.Session.Issuer,
                        access.Session.Subject,
                        access.Session.Email,
                        access.Session.EmailVerified,
                        access.Session.DisplayName);
                    var accepted = await _memberships
                        .AcceptInvitationAsync(token, claims, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(accepted);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapDelete(
            "/api/auth/hosted/invitations/{invitationId}",
            async (string invitationId, HttpContext context, CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var invitation = await _memberships
                        .GetInvitationAsync(invitationId, cancellationToken)
                        .ConfigureAwait(false);
                    if (invitation is null)
                    {
                        await RecordHostedDenialAsync(
                                "hosted.invitation.denied",
                                accountId: null,
                                organizationId: null,
                                HostedIdentityErrorCodes.InvitationInvalid,
                                targetId: invitationId,
                                actorId: access.Me.UserId,
                                cancellationToken)
                            .ConfigureAwait(false);
                        throw new HostedIdentityException(
                            HostedIdentityErrorCodes.InvitationInvalid,
                            404,
                            "The invitation was not found.");
                    }
                    var membership = await RequireMembershipAsync(
                            access.Me,
                            invitation.AccountId,
                            invitation.OrganizationId,
                            cancellationToken,
                            HostedAccountRoleNames.AccountOwner,
                            HostedAccountRoleNames.AccountAdmin)
                        .ConfigureAwait(false);
                    var revoked = await _memberships.RevokeInvitationAsync(
                            invitationId,
                            membership.MemberId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(revoked);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });

        app.MapPost(
            "/api/auth/hosted/tenant/resolve",
            async (
                HostedTenantResolveRequest request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var membership = await RequireMembershipAsync(
                            access.Me,
                            request.AccountId,
                            request.OrganizationId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var organization = (membership.Organizations ?? [])
                        .FirstOrDefault(item =>
                            string.Equals(item.OrganizationId, request.OrganizationId,
                                StringComparison.Ordinal));
                    if (organization is null)
                    {
                        await RecordHostedDenialAsync(
                                "hosted.tenant.resolve.denied",
                                request.AccountId,
                                request.OrganizationId,
                                HostedIdentityErrorCodes.TenantNotFound,
                                targetId: request.OrganizationId,
                                actorId: access.Me.UserId,
                                cancellationToken)
                            .ConfigureAwait(false);
                        throw new HostedIdentityException(
                            HostedIdentityErrorCodes.TenantNotFound,
                            404,
                            "The customer account or organization was not found.");
                    }

                    var principal = BuildCustomerPrincipal(access.Me, membership, organization);
                    _authorization.Require(
                        principal,
                        HostedRouteKinds.AccountMetadata,
                        request.AccountId,
                        request.OrganizationId,
                        "account.read");
                    var resolved = await _tenantResolution.ResolveAsync(
                            new TenantResolutionRequest
                            {
                                AccountId = request.AccountId,
                                OrganizationId = request.OrganizationId,
                                PrincipalId = access.Session.UserId,
                                JobId = request.JobId,
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                    using var scope = TenantContextScope.Begin(resolved);
                    return Results.Ok(resolved);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });

        app.MapPost(
            "/api/auth/hosted/credentials",
            async (
                HostedCredentialCreateRequestDto request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var membership = await RequireMembershipAsync(
                            access.Me,
                            request.AccountId,
                            request.OrganizationId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var organization = (membership.Organizations ?? [])
                        .FirstOrDefault(item =>
                            string.Equals(item.OrganizationId, request.OrganizationId,
                                StringComparison.Ordinal))
                        ?? throw new HostedIdentityException(
                            HostedIdentityErrorCodes.TenantNotFound,
                            404,
                            "The customer account or organization was not found.");
                    var principal = BuildCustomerPrincipal(access.Me, membership, organization);
                    var issued = await _credentials.CreateAsync(
                            new HostedCredentialCreateRequest
                            {
                                Kind = request.Kind,
                                AccountId = request.AccountId,
                                OrganizationId = request.OrganizationId,
                                Name = request.Name,
                                Scopes = request.Scopes ?? [],
                                ExpiresAt = request.ExpiresAt,
                                ServiceIdentityId = request.ServiceIdentityId,
                                AgentId = request.AgentId,
                            },
                            principal,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Json(issued,
                        statusCode: StatusCodes.Status201Created);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapPost(
            "/api/auth/hosted/credentials/validate",
            async (
                HostedCredentialValidateRequest request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    var token = RequireBearerToken(context);
                    var validated = await _credentials.ValidateForRouteAsync(
                            token,
                            request.RouteKind,
                            request.TargetAccountId,
                            request.TargetOrganizationId,
                            request.RequiredPermission,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        credential = validated.Credential,
                        principal = validated.Principal,
                    });
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapPost(
            "/api/auth/hosted/credentials/{credentialId}/rotate",
            async (string credentialId, HttpContext context, CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var existing = await _credentials.GetAsync(credentialId, cancellationToken)
                        .ConfigureAwait(false)
                        ?? throw new HostedIdentityException(
                            HostedIdentityErrorCodes.CredentialInvalid,
                            404,
                            "The hosted credential was not found.");
                    var principal = await BuildCredentialActorAsync(
                            access.Me,
                            existing,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var rotated = await _credentials.RotateAsync(
                            credentialId,
                            principal,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(rotated);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
        app.MapPost(
            "/api/auth/hosted/credentials/{credentialId}/revoke",
            async (string credentialId, HttpContext context, CancellationToken cancellationToken) =>
            {
                try
                {
                    var access = await RequireCustomerMeAsync(
                            context,
                            requireCsrf: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var existing = await _credentials.GetAsync(credentialId, cancellationToken)
                        .ConfigureAwait(false)
                        ?? throw new HostedIdentityException(
                            HostedIdentityErrorCodes.CredentialInvalid,
                            404,
                            "The hosted credential was not found.");
                    var principal = await BuildCredentialActorAsync(
                            access.Me,
                            existing,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var revoked = await _credentials.RevokeAsync(
                            credentialId,
                            principal,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(revoked);
                }
                catch (Exception exception) when (IsHandled(exception))
                {
                    return ErrorResult(exception);
                }
            });
    }

    public async Task<IResult> HandleMeAsync(
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var plane = ResolveRequestedPlane(context);
            if (plane == IdentityPlanes.Operator)
            {
                if (!context.Request.Cookies.TryGetValue(
                        OperatorSessionCookie,
                        out var operatorToken)
                    || string.IsNullOrWhiteSpace(operatorToken))
                {
                    throw new HostedIdentityException(
                        HostedIdentityErrorCodes.SessionInvalid,
                        401,
                        "A hosted operator session is required.");
                }

                var operatorMe = await _operatorAuth.BuildMeAsync(operatorToken, cancellationToken)
                    .ConfigureAwait(false);
                return Results.Ok(operatorMe);
            }

            if (!context.Request.Cookies.TryGetValue(CustomerSessionCookie, out var customerToken)
                || string.IsNullOrWhiteSpace(customerToken))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.SessionInvalid,
                    401,
                    "A hosted customer session is required.");
            }

            var customerMe = await _customerAuth.BuildMeAsync(customerToken, cancellationToken)
                .ConfigureAwait(false);
            return Results.Ok(customerMe);
        }
        catch (Exception exception) when (IsHandled(exception))
        {
            return ErrorResult(exception, mapSessionErrors: true);
        }
    }

    private async Task<IResult> BeginLoginAsync(
        HttpContext context,
        string plane,
        CancellationToken cancellationToken)
    {
        try
        {
            var clientKey = ClientKey(context);
            var authorize = plane == IdentityPlanes.Operator
                ? await _operatorAuth.BeginSignInAsync(clientKey, cancellationToken)
                    .ConfigureAwait(false)
                : await _customerAuth.BeginSignInAsync(clientKey, cancellationToken)
                    .ConfigureAwait(false);
            return Results.Redirect(authorize.AuthorizationUrl);
        }
        catch (Exception exception) when (IsHandled(exception))
        {
            var (state, code) = RedirectState(exception);
            return Results.Redirect(RedirectToHostedAuth(plane, state, code));
        }
    }

    private async Task<IResult> CompleteLoginAsync(
        HttpContext context,
        string plane,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var providerError = query["error"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(providerError))
        {
            var state = string.Equals(providerError, "access_denied", StringComparison.OrdinalIgnoreCase)
                ? "denied"
                : "error";
            return Results.Redirect(RedirectToHostedAuth(plane, state, providerError));
        }

        var code = query["code"].FirstOrDefault() ?? string.Empty;
        var oidcState = query["state"].FirstOrDefault() ?? string.Empty;
        var callbackOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
        try
        {
            HostedSessionTokens tokens;
            if (plane == IdentityPlanes.Operator)
            {
                var signIn = await _operatorAuth.CompleteSignInAsync(
                        code,
                        oidcState,
                        callbackOrigin,
                        ClientKey(context),
                        cancellationToken)
                    .ConfigureAwait(false);
                tokens = signIn.Tokens;
            }
            else
            {
                var signIn = await _customerAuth.CompleteSignInAsync(
                        code,
                        oidcState,
                        callbackOrigin,
                        ClientKey(context),
                        cancellationToken)
                    .ConfigureAwait(false);
                tokens = signIn.Tokens;
            }

            SetHostedCookies(context, plane, tokens);
            return Results.Redirect(RedirectToHostedAuth(plane, "consent", null));
        }
        catch (Exception exception) when (IsHandled(exception))
        {
            var (state, failureCode) = RedirectState(exception);
            return Results.Redirect(RedirectToHostedAuth(plane, state, failureCode));
        }
    }

    private async Task<IResult> LogoutAsync(
        HttpContext context,
        string plane,
        CancellationToken cancellationToken)
    {
        try
        {
            var token = context.Request.Cookies[SessionCookieFor(plane)];
            if (!string.IsNullOrWhiteSpace(token))
            {
                var session = await _sessions.GetByTokenAsync(token, cancellationToken)
                    .ConfigureAwait(false);
                if (session is not null)
                {
                    await RequireCsrfAsync(context, token, cancellationToken).ConfigureAwait(false);
                    if (plane == IdentityPlanes.Operator)
                    {
                        _ = await _operatorAuth.SignOutAsync(token, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        _ = await _customerAuth.SignOutAsync(token, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }

            ClearHostedCookies(context, plane);
            return Results.NoContent();
        }
        catch (Exception exception) when (IsHandled(exception))
        {
            return ErrorResult(exception, mapSessionErrors: true);
        }
    }

    private async Task<(HostedSessionRecord Session, HostedMeResponse Me)> RequireCustomerMeAsync(
        HttpContext context,
        bool requireCsrf,
        CancellationToken cancellationToken)
    {
        var token = context.Request.Cookies[CustomerSessionCookie];
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "A hosted customer session is required.");
        }

        if (requireCsrf)
        {
            await RequireCsrfAsync(context, token, cancellationToken).ConfigureAwait(false);
        }

        var session = await _sessions.GetByTokenAsync(token, cancellationToken).ConfigureAwait(false)
            ?? throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The hosted customer session is invalid or has expired.");
        if (!string.Equals(session.Plane, IdentityPlanes.Customer, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The session does not belong to the customer identity plane.");
        }

        var me = await _customerAuth.BuildMeAsync(token, cancellationToken).ConfigureAwait(false);
        return (session, me);
    }

    private async Task<(HostedSessionRecord Session, HostedMeResponse Me)> RequireOperatorMeAsync(
        HttpContext context,
        bool requireCsrf,
        CancellationToken cancellationToken)
    {
        var token = context.Request.Cookies[OperatorSessionCookie];
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "A hosted operator session is required.");
        }

        if (requireCsrf)
        {
            await RequireCsrfAsync(context, token, cancellationToken).ConfigureAwait(false);
        }

        var session = await _sessions.GetByTokenAsync(token, cancellationToken).ConfigureAwait(false)
            ?? throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The hosted operator session is invalid or has expired.");
        if (!string.Equals(session.Plane, IdentityPlanes.Operator, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The session does not belong to the operator identity plane.");
        }

        var me = await _operatorAuth.BuildMeAsync(token, cancellationToken).ConfigureAwait(false);
        return (session, me);
    }

    private Task RequireCsrfAsync(
        HttpContext context,
        string sessionToken,
        CancellationToken cancellationToken)
    {
        var csrf = context.Request.Headers["X-CSRF-Token"].ToString();
        if (string.IsNullOrWhiteSpace(csrf))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CsrfInvalid,
                403,
                "A valid hosted CSRF token is required.");
        }

        return ValidateCsrfCoreAsync(sessionToken, csrf, cancellationToken);
    }

    private async Task ValidateCsrfCoreAsync(
        string sessionToken,
        string csrf,
        CancellationToken cancellationToken)
    {
        if (!await _sessions.ValidateCsrfAsync(sessionToken, csrf, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CsrfInvalid,
                403,
                "A valid hosted CSRF token is required.");
        }
    }

    private async Task<SupportAccessGrantRecord> LoadSupportGrantAsync(
        string grantId,
        HostedMeResponse me,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _plane.Support.GetAsync(grantId, cancellationToken).ConfigureAwait(false);
        }
        catch (PlatformNotFoundException)
        {
            await RecordHostedDenialAsync(
                    "hosted.support_consent.denied",
                    accountId: null,
                    organizationId: null,
                    HostedIdentityErrorCodes.SupportGrantInvalid,
                    targetId: grantId,
                    actorId: me.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                404,
                "The support access request was not found.");
        }
        catch (PlatformValidationException)
        {
            await RecordHostedDenialAsync(
                    "hosted.support_consent.denied",
                    accountId: null,
                    organizationId: null,
                    HostedIdentityErrorCodes.SupportGrantInvalid,
                    targetId: grantId,
                    actorId: me.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                404,
                "The support access request was not found.");
        }
    }

    private async Task<HostedMeMembership> RequireSupportAccountOwnerAsync(
        HostedMeResponse me,
        SupportAccessGrantRecord grant,
        CancellationToken cancellationToken)
    {
        var membership = (me.AccountMemberships ?? []).FirstOrDefault(item =>
            string.Equals(item.AccountId, grant.AccountId, StringComparison.Ordinal));
        if (membership is null
            || !membership.Roles.Contains(HostedAccountRoleNames.AccountOwner, StringComparer.Ordinal))
        {
            await RecordHostedDenialAsync(
                    "hosted.support_consent.denied",
                    grant.AccountId,
                    grant.OrganizationId,
                    HostedIdentityErrorCodes.TenantForbidden,
                    targetId: grant.GrantId,
                    actorId: me.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantForbidden,
                403,
                "Only an active account owner can review support access requests.");
        }

        return membership;
    }

    private HostedSupportConsentResponse BuildSupportConsent(
        SupportAccessGrantRecord grant,
        HostedMeMembership membership,
        string userId) =>
        new(
            grant.GrantId,
            grant.AccountId,
            membership.AccountDisplayName,
            grant.OrganizationId,
            grant.OrganizationId,
            grant.Scope,
            grant.Reason,
            MapSupportConsentState(grant, userId),
            grant.ExpiresAt);

    private string MapSupportConsentState(SupportAccessGrantRecord grant, string userId)
    {
        var now = _clock.UtcNow;
        if (grant.Status is SupportAccessGrantStatuses.Denied or SupportAccessGrantStatuses.Revoked)
        {
            return grant.Status;
        }

        if (grant.Status == SupportAccessGrantStatuses.Expired
            || (grant.ExpiresAt is not null && grant.ExpiresAt <= now))
        {
            return "expired";
        }

        if (grant.Status is SupportAccessGrantStatuses.Approved or SupportAccessGrantStatuses.Active)
        {
            return "approved";
        }

        if (string.Equals(grant.CustomerConsentByUserId, userId, StringComparison.Ordinal))
        {
            return "approved";
        }

        return "pending";
    }

    private async Task<HostedMeMembership> RequireMembershipAsync(
        HostedMeResponse me,
        string accountId,
        string? organizationId,
        CancellationToken cancellationToken,
        params string[] allowedRoles)
    {
        var membership = (me.AccountMemberships ?? []).FirstOrDefault(item =>
            string.Equals(item.AccountId, accountId, StringComparison.Ordinal));
        if (membership is null)
        {
            await RecordHostedDenialAsync(
                    "hosted.route.denied",
                    accountId,
                    organizationId,
                    HostedIdentityErrorCodes.TenantForbidden,
                    targetId: accountId,
                    actorId: me.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantForbidden,
                403,
                "An active membership in this customer account is required.");
        }

        if (allowedRoles.Length > 0
            && !membership.Roles.Any(role =>
                allowedRoles.Contains(role, StringComparer.Ordinal)))
        {
            await RecordHostedDenialAsync(
                    "hosted.route.denied",
                    accountId,
                    organizationId,
                    HostedIdentityErrorCodes.TenantForbidden,
                    targetId: accountId,
                    actorId: me.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantForbidden,
                403,
                "The account role does not allow this action.");
        }

        return membership;
    }

    private async Task RecordHostedDenialAsync(
        string action,
        string? accountId,
        string? organizationId,
        string reason,
        string? targetId,
        string? actorId,
        CancellationToken cancellationToken)
    {
        var actor = string.IsNullOrWhiteSpace(actorId)
            ? PlatformActor.System("hosted-route")
            : PlatformActor.Customer(actorId);
        var audit = HostedAuditEvents.Create(
            _clock.UtcNow,
            actor,
            action,
            "hosted_route",
            HostedAuditEvents.SafeTargetId(targetId, "hosted_route"),
            accountId,
            organizationId,
            PlatformAuditOutcomes.Denied,
            reason);
        try
        {
            await _audit.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Preserve the original denial if the audit write fails.
        }
    }

    private static HostedPrincipal BuildCustomerPrincipal(
        HostedMeResponse me,
        HostedMeMembership membership,
        HostedMeOrganization organization) => new()
    {
        PrincipalId = me.UserId,
        PrincipalType = HostedPrincipalTypes.CustomerUser,
        AccountId = membership.AccountId,
        OrganizationId = organization.OrganizationId,
        AccountRoles = membership.Roles,
        OrganizationRoles = organization.Roles,
        Permissions = me.Permissions ?? [],
        Scopes = [],
    };

    private async Task<HostedPrincipal> BuildCredentialActorAsync(
        HostedMeResponse me,
        HostedCredentialRecord credential,
        CancellationToken cancellationToken)
    {
        var membership = await RequireMembershipAsync(
                me,
                credential.AccountId,
                credential.OrganizationId,
                cancellationToken)
            .ConfigureAwait(false);
        var organization = (membership.Organizations ?? []).FirstOrDefault(item =>
            string.Equals(item.OrganizationId, credential.OrganizationId, StringComparison.Ordinal));
        if (organization is null)
        {
            await RecordHostedDenialAsync(
                    "hosted.route.denied",
                    credential.AccountId,
                    credential.OrganizationId,
                    HostedIdentityErrorCodes.CrossTenantDenied,
                    targetId: credential.CredentialId,
                    actorId: me.UserId,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CrossTenantDenied,
                403,
                "The hosted credential is bound to another tenant.");
        }

        return BuildCustomerPrincipal(me, membership, organization);
    }

    private static string RequireBearerToken(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString().Trim();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || header.Length <= prefix.Length)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CredentialInvalid,
                401,
                "A hosted credential bearer token is required.");
        }

        return header[prefix.Length..].Trim();
    }

    private static string ResolveRequestedPlane(HttpContext context)
    {
        var plane = context.Request.Query["plane"].FirstOrDefault()?.Trim();
        return string.Equals(plane, IdentityPlanes.Operator, StringComparison.Ordinal)
            ? IdentityPlanes.Operator
            : IdentityPlanes.Customer;
    }

    private static bool HasAnyHostedCookie(HttpContext context) =>
        context.Request.Cookies.ContainsKey(CustomerSessionCookie)
        || context.Request.Cookies.ContainsKey(OperatorSessionCookie)
        || context.Request.Cookies.ContainsKey(CustomerCsrfCookie)
        || context.Request.Cookies.ContainsKey(OperatorCsrfCookie);

    private static string SessionCookieFor(string plane) =>
        plane == IdentityPlanes.Operator ? OperatorSessionCookie : CustomerSessionCookie;

    private static string CsrfCookieFor(string plane) =>
        plane == IdentityPlanes.Operator ? OperatorCsrfCookie : CustomerCsrfCookie;

    private static string ClientKey(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static void SetHostedCookies(
        HttpContext context,
        string plane,
        HostedSessionTokens tokens)
    {
        context.Response.Cookies.Append(
            SessionCookieFor(plane),
            tokens.SessionToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Expires = tokens.Session.ExpiresAt,
            });
        context.Response.Cookies.Append(
            CsrfCookieFor(plane),
            tokens.CsrfToken,
            new CookieOptions
            {
                HttpOnly = false,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Expires = tokens.Session.ExpiresAt,
            });
    }

    private static void ClearHostedCookies(HttpContext context, string plane)
    {
        foreach (var name in new[] { SessionCookieFor(plane), CsrfCookieFor(plane) })
        {
            context.Response.Cookies.Delete(
                name,
                new CookieOptions
                {
                    HttpOnly = name == SessionCookieFor(plane),
                    Secure = true,
                    SameSite = SameSiteMode.Lax,
                    Path = "/",
                });
        }
    }

    private static string RedirectToHostedAuth(string plane, string state, string? code)
    {
        var builder = new StringBuilder("/hosted-auth?plane=");
        builder.Append(Uri.EscapeDataString(plane));
        builder.Append("&state=");
        builder.Append(Uri.EscapeDataString(state));
        if (!string.IsNullOrWhiteSpace(code))
        {
            builder.Append("&code=");
            builder.Append(Uri.EscapeDataString(code));
        }

        return builder.ToString();
    }

    private static bool IsHandled(Exception exception) =>
        exception is HostedIdentityException
            or PlatformNotFoundException
            or PlatformValidationException
            or PlatformConflictException
            or PlatformAccessDeniedException
            or PlatformInvalidTransitionException;

    private static IResult ErrorResult(Exception exception, bool mapSessionErrors = false)
    {
        var (status, code, message) = exception switch
        {
            HostedIdentityException hosted => (
                hosted.StatusCode,
                mapSessionErrors && hosted.Code is (HostedIdentityErrorCodes.SessionInvalid
                    or HostedIdentityErrorCodes.SessionExpired
                    or HostedIdentityErrorCodes.SessionRevoked)
                    ? "hosted_session_expired"
                    : hosted.Code,
                hosted.Message),
            PlatformNotFoundException platform => (404, platform.Code, platform.Message),
            PlatformValidationException platform => (400, platform.Code, platform.Message),
            PlatformConflictException platform => (409, platform.Code, platform.Message),
            PlatformAccessDeniedException platform => (403, platform.Code, platform.Message),
            PlatformInvalidTransitionException platform => (409, platform.Code, platform.Message),
            _ => (500, "hosted_error", "The hosted identity request failed."),
        };
        return Results.Json(new { error = message, code }, statusCode: status);
    }

    private static (string State, string Code) RedirectState(Exception exception)
    {
        var code = exception switch
        {
            HostedIdentityException hosted => hosted.Code,
            PlatformAccessDeniedException platform => platform.Code,
            PlatformNotFoundException platform => platform.Code,
            PlatformConflictException platform => platform.Code,
            PlatformValidationException platform => platform.Code,
            _ => "hosted_error",
        };
        var state = code switch
        {
            HostedIdentityErrorCodes.TokenExpired
                or HostedIdentityErrorCodes.InvalidState
                or HostedIdentityErrorCodes.PkceFailed
                or HostedIdentityErrorCodes.NonceMismatch
                or HostedIdentityErrorCodes.IssuerMismatch
                or HostedIdentityErrorCodes.AudienceMismatch
                or HostedIdentityErrorCodes.CallbackOriginDenied
                or HostedIdentityErrorCodes.SessionExpired
                or HostedIdentityErrorCodes.SessionInvalid
                or HostedIdentityErrorCodes.SessionRevoked => "expired",
            HostedIdentityErrorCodes.EmailUnverified
                or HostedIdentityErrorCodes.MfaRequired
                or HostedIdentityErrorCodes.UnknownRole
                or HostedIdentityErrorCodes.TrustPathConflict
                or HostedIdentityErrorCodes.RateLimited
                or HostedIdentityErrorCodes.AccountSuspended
                or HostedIdentityErrorCodes.TenantForbidden
                or HostedIdentityErrorCodes.OrganizationDisabled => "denied",
            _ => "error",
        };
        return (state, code);
    }
}
