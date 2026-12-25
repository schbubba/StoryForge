using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityService
{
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

}
