using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

public enum SecurityMode
{
    LocalOwner,
    Network,
}

internal sealed record AuthIdentity(
    string Actor,
    string[] Scopes,
    string Kind,
    string? SessionId,
    string? CsrfHash,
    string UserId = UserIds.LocalOwner,
    string DisplayName = "Local owner",
    string PrincipalType = RbacPrincipal.HumanType,
    string? ServiceIdentityId = null,
    string? DelegatedByUserId = null,
    string? OrganizationId = null,
    string? AgentId = null)
{
    public bool Has(string scope) => Scopes.Contains(scope, StringComparer.Ordinal);
}


internal sealed record SessionGrant(string Token, string CsrfToken, DateTimeOffset ExpiresAt);

internal sealed record PairingGrant(
    string Code,
    string Url,
    string Fingerprint,
    string[] Scopes,
    DateTimeOffset ExpiresAt);

internal sealed record CreatedToken(
    string TokenId,
    string Name,
    string Prefix,
    string Token,
    string[] Scopes,
    DateTimeOffset ExpiresAt);

/// <summary>The scope one endpoint requires, independent of its path.</summary>
internal sealed record RequiredScope(string Scope, bool AgentExecution = false);

/// <summary>
/// The Network mode security service. It owns the owner account, sessions,
/// CSRF, bearer tokens and pairing. LocalOwner mode uses none of it.
/// </summary>
internal sealed class SecurityService
{
    public const string SessionCookie = "sf_session";
    public const string CsrfCookie = "sf_csrf";
    internal static readonly string[] AllScopes =
    [
        "read", "run", "approve", "admin",
        "audit-read", "audit-export", "audit-admin",
    ];
    private static readonly char[] CodeAlphabet =
        "ABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray();
    // A fixed valid digest so unknown and inactive login names still pay for
    // one PBKDF2 derivation before the generic failure.
    internal const string DummyPasswordSalt = "AAECAwQFBgcICQoLDA0ODw==";
    internal const string DummyPasswordHash = "kprU2B1oWbWVUsVfwrPl+pbPm0yJVTw3zC6MmQ2B1Dw=";

    private readonly SecurityStore _store;
    private readonly LoginLimiter _limiter;
    private readonly Func<string, string, string, bool> _verifyPassword;
    private string? _setupToken;
    private string? _setupTokenFile;

    public SecurityService(
        SecurityMode mode,
        string dataDirectory,
        string bindAddress,
        string? certificatePath,
        string? certificatePassword,
        bool createCertificate,
        AuditTrail? audit = null,
        Func<string, string, string, bool>? verifyPassword = null)
    {
        Mode = mode;
        DataDirectory = Path.GetFullPath(dataDirectory);
        _store = new SecurityStore(Path.Combine(DataDirectory, "app.db"));
        _limiter = new LoginLimiter(DataDirectory, "login");
        _verifyPassword = verifyPassword ?? PasswordHash.Verify;
        Audit = audit;
        Events = new AuthEventLog(DataDirectory, audit: audit);

        if (mode == SecurityMode.Network)
        {
            Certificate = TlsCertificate.Ensure(
                DataDirectory,
                bindAddress,
                certificatePath,
                certificatePassword,
                createCertificate);
            Fingerprint = TlsCertificate.Fingerprint(Certificate);
            if (!_store.HasOwner())
            {
                throw new InvalidOperationException(
                    "Network mode needs an owner account. Start in LocalOwner mode and run setup first.");
            }
        }

        if (!_store.HasOwner())
        {
            _setupToken = NewSecret();
            SetupTokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
        }
    }

    public SecurityMode Mode { get; }

    public string DataDirectory { get; }

    public X509Certificate2? Certificate { get; }

    public string? Fingerprint { get; }

    /// <summary>The one-time token printed at startup; null once an owner exists.</summary>
    public string? SetupToken => _setupToken;

    public DateTimeOffset? SetupTokenExpiresAt { get; private set; }

    public SecurityStore Store => _store;

    public AuthEventLog Events { get; }

    internal AuditTrail? Audit { get; }

    /// <summary>The implicit local identity for the one local owner user.</summary>
    public AuthIdentity LocalIdentity() => new(
        "local",
        AllScopes,
        "local",
        null,
        null,
        UserIds.LocalOwner,
        DisplayNameFor(UserIds.LocalOwner, "Local owner"));

    /// <summary>
    /// Write the setup token to an owner-only file when stdout is redirected into
    /// a log, and return its path. A terminal gets the token directly, so the
    /// return value is null. The file is deleted once setup succeeds.
    /// </summary>
    public string? PrepareSetupToken(string directory, bool outputRedirected)
    {
        if (_setupToken is null || !outputRedirected)
        {
            return null;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var path = Path.Combine(directory, "setup-token");
        File.WriteAllText(path, _setupToken);
        HostPermissions.RestrictFile(path);
        _setupTokenFile = path;
        return path;
    }

    internal void RestoreSetupToken(string? token, DateTimeOffset? expiresAt)
    {
        _setupToken = token;
        SetupTokenExpiresAt = expiresAt;
    }

    public string? TrySetup(string token, string name, string password, bool isLoopback)
    {
        if (!isLoopback)
        {
            return "Owner setup is loopback only.";
        }

        if (_store.HasOwner())
        {
            return "An owner already exists.";
        }

        if (_setupToken is null
            || SetupTokenExpiresAt is null
            || SetupTokenExpiresAt <= DateTimeOffset.UtcNow
            || !FixedEquals(token, _setupToken))
        {
            return "The setup token is invalid or expired.";
        }

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length < 2)
        {
            return "The owner name must be at least two characters.";
        }

        if (password.Length < 12)
        {
            return "The password must be at least 12 characters.";
        }

        var (salt, hash) = PasswordHash.Create(password);
        _store.CreateOwner(name.Trim(), salt, hash);
        _setupToken = null;
        RemoveSetupTokenFile();
        return null;
    }

    public (SessionGrant? Grant, string? Error) Login(
        string name,
        string password,
        string remoteAddress)
    {
        var trimmedName = name.Trim();
        var addressKey = "address|" + remoteAddress;
        var accountKey = "account|" + trimmedName.ToLowerInvariant() + "|" + remoteAddress;
        if (_limiter.IsLocked(addressKey) || _limiter.IsLocked(accountKey))
        {
            return (null, "Too many failed attempts. Try again shortly.");
        }

        var owner = _store.GetOwner();
        if (owner is not null
            && string.Equals(owner.Name, trimmedName, StringComparison.Ordinal))
        {
            var ownerPasswordMatches = _verifyPassword(password, owner.Salt, owner.Hash);
            var ownerActive = IsActive(owner.UserId);
            if (!ownerActive || !ownerPasswordMatches)
            {
                FailLogin(addressKey, accountKey);
                return (null, "The name or password is wrong.");
            }

            _limiter.Succeed(accountKey);
            return (CreateSession(
                owner.Name,
                AllScopes,
                "owner",
                TimeSpan.FromHours(12),
                owner.UserId), null);
        }

        var login = _store.FindUserLogin(trimmedName);
        var salt = login?.Salt ?? DummyPasswordSalt;
        var hash = login?.Hash ?? DummyPasswordHash;
        var userPasswordMatches = _verifyPassword(password, salt, hash);
        var userActive = login is not null
            && string.Equals(login.Status, "active", StringComparison.Ordinal);
        if (login is null || !userActive || !userPasswordMatches)
        {
            FailLogin(addressKey, accountKey);
            return (null, "The name or password is wrong.");
        }

        _limiter.Succeed(accountKey);
        return (CreateSession(
            login.DisplayName,
            AllScopes,
            "user",
            TimeSpan.FromHours(12),
            login.UserId), null);
    }

    private void FailLogin(string addressKey, string accountKey)
    {
        _limiter.Fail(addressKey);
        _limiter.Fail(accountKey);
    }

    /// <summary>
    /// Change the owner password and revoke every other session and device.
    /// False means the current password is wrong and nothing changed.
    /// </summary>
    public bool ChangePassword(
        string currentPassword,
        string newPassword,
        string? keepSessionId,
        string? userId = null,
        string? principalType = null)
    {
        if (string.Equals(principalType, RbacPrincipal.ServiceType, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(userId)
            && !string.Equals(userId, UserIds.LocalOwner, StringComparison.Ordinal))
        {
            var login = _store.FindUserLoginByUserId(userId);
            if (login is null
                || !PasswordHash.Verify(currentPassword, login.Salt, login.Hash))
            {
                return false;
            }

            var (userSalt, userHash) = PasswordHash.Create(newPassword);
            _store.ChangeUserPassword(userId, userSalt, userHash, keepSessionId);
            return true;
        }

        var owner = _store.GetOwner();
        if (owner is null
            || !PasswordHash.Verify(currentPassword, owner.Salt, owner.Hash))
        {
            return false;
        }

        var (salt, hash) = PasswordHash.Create(newPassword);
        _store.ChangeOwnerPassword(salt, hash, keepSessionId);
        return true;
    }

    /// <summary>
    /// Local recovery: remove the owner, additional users, organizations,
    /// roles, service identities, connection records, connection grants and
    /// all owner, user, service-identity, API-token, session and pairing
    /// credentials, then issue a fresh setup token. Project records, runs,
    /// artifacts and local owner preferences stay. Runtime vault secrets and
    /// the separate audit service are not touched.
    /// </summary>
    public void ResetOwner()
    {
        if (Mode != SecurityMode.LocalOwner)
        {
            throw new InvalidOperationException(
                "Owner reset is local only. Stop Network mode first.");
        }

        _store.ResetSecurity();
        _limiter.Reset();
        _setupToken = NewSecret();
        SetupTokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
        Events.Write(
            "owner_reset",
            "success",
            detail: "local CLI");
    }

    public SessionGrant CreateSession(
        string actor,
        string[] scopes,
        string kind,
        TimeSpan lifetime,
        string? userId = null,
        string? organizationId = null)
    {
        var token = NewSecret();
        var csrf = NewSecret();
        var now = DateTimeOffset.UtcNow;
        _store.CreateSession(new SessionRecord(
            PasswordHash.Hash(token),
            actor,
            scopes,
            PasswordHash.Hash(csrf),
            kind,
            now,
            now.Add(lifetime),
            null,
            userId ?? UserIds.LocalOwner,
            organizationId));
        return new SessionGrant(token, csrf, now.Add(lifetime));
    }

    public AuthIdentity? Authenticate(HttpContext context)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization[7..].Trim();
            if (token.Length > 0)
            {
                var now = DateTimeOffset.UtcNow;
                var tokenHash = PasswordHash.Hash(token);
                var delegation = _store.FindMcpDelegation(tokenHash);
                if (delegation is not null
                    && delegation.RevokedAt is null
                    && delegation.ExpiresAt > now
                    && IsActive(delegation.UserId)
                    && IsActiveOrganization(delegation.OrganizationId))
                {
                    return new AuthIdentity(
                        DisplayNameFor(delegation.UserId, delegation.Actor),
                        delegation.Scopes,
                        "mcp-delegation",
                        null,
                        null,
                        delegation.UserId,
                        DisplayNameFor(delegation.UserId, delegation.Actor),
                        OrganizationId: delegation.OrganizationId);
                }

                var serviceToken = _store.FindServiceToken(tokenHash);
                if (serviceToken is not null)
                {
                    if (serviceToken.RevokedAt is not null
                        || (serviceToken.ExpiresAt is not null && serviceToken.ExpiresAt <= now))
                    {
                        return null;
                    }

                    var service = _store.GetServiceIdentityById(serviceToken.ServiceIdentityId);
                    var organization = service is null
                        ? null
                        : _store.GetOrganization(service.OrganizationId);
                    if (service is null
                        || organization is null
                        || !string.Equals(service.Status, "active", StringComparison.Ordinal)
                        || !string.Equals(organization.Status, "active", StringComparison.Ordinal))
                    {
                        return null;
                    }

                    _store.MarkServiceTokenUsed(serviceToken.TokenId, now);
                    var delegatedBy = serviceToken.CreatedByUserId
                        ?? service.CreatedByUserId
                        ?? UserIds.LocalOwner;
                    var agentId = _store.GetAgentIdForServiceIdentity(service.ServiceIdentityId);
                    return new AuthIdentity(
                        service.Name,
                        serviceToken.Scopes,
                        "service-token",
                        null,
                        null,
                        delegatedBy,
                        service.Name,
                        RbacPrincipal.ServiceType,
                        service.ServiceIdentityId,
                        delegatedBy,
                        AgentId: agentId);
                }

                var record = _store.FindToken(tokenHash);
                if (record is not null
                    && record.RevokedAt is null
                    && (record.ExpiresAt is null || record.ExpiresAt > now)
                    && IsActive(record.UserId)
                    && IsActiveOrganization(record.OrganizationId))
                {
                    // The list needs to tell a live token from an unused one.
                    _store.MarkTokenUsed(record.TokenId, now);
                    return new AuthIdentity(
                        record.Name,
                        record.Scopes,
                        "token",
                        null,
                        null,
                        record.UserId,
                        DisplayNameFor(record.UserId, record.Name),
                        OrganizationId: record.OrganizationId);
                }
            }

            return null;
        }

        var cookie = context.Request.Cookies[SessionCookie];
        if (string.IsNullOrEmpty(cookie))
        {
            return null;
        }

        var session = _store.FindSession(PasswordHash.Hash(cookie), DateTimeOffset.UtcNow);
        return session is null
            || !IsActive(session.UserId)
            || !IsActiveOrganization(session.OrganizationId)
            ? null
            : new AuthIdentity(
                session.Actor,
                session.Scopes,
                session.Kind,
                session.IdHash,
                session.CsrfHash,
                session.UserId,
                DisplayNameFor(session.UserId, session.Actor),
                OrganizationId: session.OrganizationId);
    }

    public bool ValidateCsrf(AuthIdentity identity, HttpContext context)
    {
        // Every cookie session needs CSRF, including paired device sessions.
        // Only credentials without a session (bearer tokens) skip the check.
        if (identity.SessionId is null)
        {
            return true;
        }

        var header = context.Request.Headers["X-CSRF-Token"].ToString();
        var cookie = context.Request.Cookies[CsrfCookie];
        return ValidateCsrfToken(identity, header, cookie);
    }

    /// <summary>Checks a CSRF token supplied by an HTML form against the cookie and session.</summary>
    public bool ValidateCsrfToken(
        AuthIdentity identity,
        string? token,
        string? cookie)
    {
        if (identity.SessionId is null)
        {
            return true;
        }

        return !string.IsNullOrEmpty(token)
            && !string.IsNullOrEmpty(cookie)
            && FixedEquals(token, cookie)
            && identity.CsrfHash is not null
            && FixedEquals(PasswordHash.Hash(token), identity.CsrfHash);
    }

    public static bool IsUnsafe(string method) =>
        HttpMethods.IsPost(method)
        || HttpMethods.IsPut(method)
        || HttpMethods.IsPatch(method)
        || HttpMethods.IsDelete(method);

    /// <summary>Endpoint metadata first, then read for GET and admin by default.</summary>
    public static bool Allows(
        AuthIdentity identity,
        string method,
        string path,
        Endpoint? endpoint = null)
    {
        if (identity.AgentId is not null
            && AgentTokenRules.HasDisallowedPersistedScopes(identity.Scopes))
        {
            return false;
        }

        // Workflow actions declare their scope on the endpoint, so a new route
        // cannot inherit a broader scope because its path looks similar.
        if (endpoint?.Metadata.GetMetadata<RequiredScope>() is { } required)
        {
            if (required.Scope == "run")
            {
                if (identity.AgentId is not null)
                {
                    // Linked agents execute only through the agent capability
                    // gate; a run scope on an agent token never opens writes.
                    return required.AgentExecution && identity.Has("agent");
                }

                return HasScope(identity, "run");
            }

            if (identity.AgentId is not null)
            {
                return required.Scope is "read" or "agent"
                    && identity.Has(required.Scope);
            }

            return HasScope(identity, required.Scope);
        }

        var route = path.ToLowerInvariant();
        if (route is "/api/auth/me" or "/api/auth/logout")
        {
            return true;
        }

        if (route.StartsWith("/api/auth/", StringComparison.Ordinal))
        {
            return identity.AgentId is null && identity.Has("admin");
        }

        // Audit access is deliberately separate from the ordinary admin scope.
        if (route.StartsWith("/api/audit", StringComparison.Ordinal))
        {
            return false;
        }

        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
        {
            return identity.Has("read");
        }

        // Validation writes nothing, so it needs read only.
        if (route.Equals("/api/workflows/validate", StringComparison.Ordinal))
        {
            return identity.Has("read");
        }

        return identity.AgentId is null && identity.Has("admin");
    }

    public static bool IsAuditScope(string scope) =>
        scope.StartsWith("audit-", StringComparison.Ordinal);

    public PairingGrant CreatePairingCode(
        string[] requestedScopes,
        string deviceName,
        string host,
        string? fingerprint,
        string? userId = null,
        bool allowAuditScopeGrant = false,
        string? organizationId = null)
    {
        var scopes = requestedScopes.Length == 0 ? ["read", "run"] : requestedScopes;
        AgentTokenRules.RejectForNonAgent(scopes);
        if (scopes.Any(scope => !AllScopes.Contains(scope, StringComparer.Ordinal)))
        {
            throw new ArgumentException(
                $"A pairing scope must be one of {string.Join(", ", AllScopes)}.");
        }

        if (!allowAuditScopeGrant && scopes.Any(IsAuditScope))
        {
            throw new ArgumentException(
                "Only an audit-admin credential can grant audit scopes.");
        }

        var code = NewCode();
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddMinutes(2);
        _store.CreatePairingCode(new PairingCodeRecord(
            PasswordHash.Hash(code),
            scopes,
            deviceName,
            now,
            expires,
            null,
            userId ?? UserIds.LocalOwner,
            organizationId));

        var query = $"code={Uri.EscapeDataString(code)}";
        if (!string.IsNullOrWhiteSpace(fingerprint))
        {
            query += $"&fingerprint={Uri.EscapeDataString(fingerprint)}";
        }

        return new PairingGrant(
            code,
            $"https://{host}/pair?{query}",
            fingerprint ?? string.Empty,
            scopes,
            expires);
    }

    public PairingCodeRecord? InspectPairingCode(string code) =>
        _store.FindPairingCode(
            PasswordHash.Hash(code.Trim()),
            DateTimeOffset.UtcNow,
            use: false);

    public (SessionGrant? Grant, string? Error) ConfirmPairing(
        string code,
        string deviceName)
    {
        var record = _store.FindPairingCode(
            PasswordHash.Hash(code.Trim()),
            DateTimeOffset.UtcNow,
            use: true);
        if (record is null)
        {
            return (null, "The pairing code is invalid, used or expired.");
        }

        var name = string.IsNullOrWhiteSpace(deviceName) ? record.DeviceName : deviceName.Trim();
        return (CreateSession(
            name,
            record.Scopes,
            "device",
            TimeSpan.FromDays(30),
            record.UserId,
            record.OrganizationId), null);
    }

    public CreatedToken CreateToken(
        string name,
        string[] requestedScopes,
        TimeSpan? lifetime = null,
        string? userId = null,
        bool allowAuditScopeGrant = false,
        string? organizationId = null)
    {
        var scopes = requestedScopes.Length == 0 ? ["read"] : requestedScopes;
        AgentTokenRules.RejectForNonAgent(scopes);
        if (scopes.Any(scope => !AllScopes.Contains(scope, StringComparer.Ordinal)))
        {
            throw new ArgumentException(
                $"A token scope must be one of {string.Join(", ", AllScopes)}.");
        }

        if (!allowAuditScopeGrant && scopes.Any(IsAuditScope))
        {
            throw new ArgumentException(
                "Only an audit-admin credential can grant audit scopes.");
        }

        var token = "sf_" + NewSecret();
        var id = NewSecret()[..16];
        var prefix = token[..11];
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now + (lifetime ?? TimeSpan.FromDays(90));
        var record = new TokenRecord(
            id,
            string.IsNullOrWhiteSpace(name) ? "token" : name.Trim(),
            prefix,
            scopes,
            now,
            expiresAt,
            null,
            null,
            userId ?? UserIds.LocalOwner,
            organizationId);
        _store.CreateToken(record, PasswordHash.Hash(token));
        return new CreatedToken(id, record.Name, prefix, token, scopes, expiresAt);
    }

    private string DisplayNameFor(string userId, string fallback)
    {
        var user = _store.GetUser(userId);
        return string.IsNullOrWhiteSpace(user?.DisplayName)
            ? fallback
            : user.DisplayName;
    }

    private bool IsActive(string userId) =>
        string.Equals(
            _store.GetUser(userId)?.Status,
            "active",
            StringComparison.Ordinal);

    private bool IsActiveOrganization(string? organizationId) =>
        string.IsNullOrWhiteSpace(organizationId)
        || string.Equals(
            _store.GetOrganization(organizationId)?.Status,
            "active",
            StringComparison.Ordinal);

    /// <summary>
    /// An admin credential satisfies every ordinary narrower scope. Audit scopes
    /// are separate: only an explicit grant or the owner session reaches them.
    /// </summary>
    private static bool HasScope(AuthIdentity identity, string scope)
    {
        if (identity.Has(scope))
        {
            return true;
        }

        if (scope is "audit-read" or "audit-export" or "audit-admin")
        {
            if (scope == "audit-read" && identity.Has("audit-export"))
            {
                return true;
            }

            return scope != "audit-admin" && identity.Has("audit-admin");
        }

        return !string.Equals(scope, "admin", StringComparison.Ordinal)
            && identity.Has("admin");
    }

    private void RemoveSetupTokenFile()
    {
        if (_setupTokenFile is null)
        {
            return;
        }

        try
        {
            File.Delete(_setupTokenFile);
        }
        catch (IOException)
        {
            // Setup succeeded; a stale 0600 file holds only an expired token.
        }
        catch (UnauthorizedAccessException)
        {
            // The same: never fail a completed setup on cleanup.
        }
        finally
        {
            _setupTokenFile = null;
        }
    }

    private static string NewSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string NewCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(10);
        return string.Create(10, bytes, (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = CodeAlphabet[source[i] % CodeAlphabet.Length];
            }
        });
    }

    private static bool FixedEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(left),
            System.Text.Encoding.UTF8.GetBytes(right));
}
