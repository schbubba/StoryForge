using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.State;

public sealed record HostedOAuthStateIssued(
    string State,
    string CodeVerifier,
    string CodeChallenge,
    string Nonce,
    string CallbackOrigin,
    DateTimeOffset ExpiresAt);

public sealed record HostedOAuthStateEntry(
    string Provider,
    string UserId,
    string OrganizationId,
    string RedirectUri,
    string CallbackOrigin,
    string ReturnRoute,
    string Nonce,
    string CodeVerifier,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Shared OAuth state/PKCE store. Only the hashed state is stored, state is
/// consumed atomically once across hosts, and provider, user, redirect URI and
/// callback origin bindings are verified before an entry is returned.
/// </summary>
public sealed class HostedOAuthStateStore
{
    public const string Table = "hosted_shared_oauth_states";
    public const string CodeVerifierKeyVariable = "CRONUSFLOW_HOSTED_OAUTH_STATE_CODE_VERIFIER_KEY";
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(10);
    private const string ProtectedVerifierPrefix = "v1:";

    private static readonly Regex ProviderPattern = new(
        "^[a-z0-9][a-z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly HostedSharedStateDatabase _database;
    private readonly byte[] _verifierKey;

    public HostedOAuthStateStore(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.OAuthState, environment);
        var read = environment ?? Environment.GetEnvironmentVariable;
        var keyText = read(CodeVerifierKeyVariable)?.Trim();
        if (string.IsNullOrWhiteSpace(keyText))
        {
            throw new HostedDataException(
                "A hosted OAuth state code-verifier encryption key is required.",
                "hosted_shared_state_configuration_invalid");
        }

        try
        {
            _verifierKey = Convert.FromBase64String(keyText);
        }
        catch (FormatException)
        {
            throw new HostedDataException(
                "The hosted OAuth state code-verifier encryption key must be base64.",
                "hosted_shared_state_configuration_invalid");
        }

        if (_verifierKey.Length is not (16 or 24 or 32))
        {
            throw new HostedDataException(
                "The hosted OAuth state code-verifier encryption key must be 16, 24 or 32 bytes.",
                "hosted_shared_state_configuration_invalid");
        }

        _database = new HostedSharedStateDatabase(options);
    }

    public static (string State, string CodeVerifier, string CodeChallenge) CreatePkce()
    {
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        return (state, verifier, CodeChallenge(verifier));
    }

    public static string CodeChallenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public async Task<HostedOAuthStateIssued> IssueAsync(
        HostedSharedScope scope,
        string? provider,
        string? userId,
        string? redirectUri,
        string? callbackOrigin,
        string? returnRoute,
        DateTimeOffset now,
        TimeSpan? lifetime = null,
        string? nonce = null,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var normalizedProvider = NormalizeProvider(provider);
        if (!HostedSharedScope.IsSafe(userId))
        {
            throw new HostedDataException("A bounded OAuth user id is required.", "oauth_state_user_invalid");
        }

        var normalizedRedirect = RequireAbsoluteUri(redirectUri, "redirect", allowHttp: true);
        var normalizedOrigin = NormalizeCallbackOrigin(callbackOrigin);
        var normalizedRoute = NormalizeReturnRoute(returnRoute);
        var normalizedNonce = string.IsNullOrEmpty(nonce) ? Base64Url(RandomNumberGenerator.GetBytes(24)) : nonce;
        if (normalizedNonce.Length > 128 || normalizedNonce.Any(char.IsControl))
        {
            throw new HostedDataException("The OAuth nonce is not valid.", "oauth_state_nonce_invalid");
        }

        var window = lifetime ?? DefaultLifetime;
        if (window <= TimeSpan.Zero || window > TimeSpan.FromMinutes(30))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }

        var (state, verifier, challenge) = CreatePkce();
        var createdAt = now.ToUniversalTime();
        var expiresAt = createdAt.Add(window);
        var stateHash = SHA256.HashData(Encoding.UTF8.GetBytes(state));

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await using (var insert = HostedSharedStateDatabase.Command(session, """
            INSERT INTO dbo.hosted_shared_oauth_states
                (scope_kind, scope_id, state_hash, provider, user_id, redirect_uri,
                 callback_origin, return_route, nonce, code_verifier, created_at, expires_at, consumed_at)
            VALUES
                (@kind, @scope, @hash, @provider, @user, @redirect,
                 @origin, @route, @nonce, @verifier, @created, @expires, NULL);
            """))
        {
            HostedIdempotencyStore.AddScope(insert, verifiedScope);
            insert.Parameters.AddWithValue("@hash", stateHash);
            insert.Parameters.AddWithValue("@provider", normalizedProvider);
            insert.Parameters.AddWithValue("@user", userId!);
            insert.Parameters.AddWithValue("@redirect", normalizedRedirect);
            insert.Parameters.AddWithValue("@origin", normalizedOrigin);
            insert.Parameters.AddWithValue("@route", normalizedRoute);
            insert.Parameters.AddWithValue("@nonce", normalizedNonce);
            insert.Parameters.AddWithValue("@verifier", ProtectVerifier(verifier, stateHash));
            insert.Parameters.AddWithValue("@created", createdAt);
            insert.Parameters.AddWithValue("@expires", expiresAt);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new HostedOAuthStateIssued(
            state,
            verifier,
            challenge,
            normalizedNonce,
            normalizedOrigin,
            expiresAt);
    }

    public async Task<HostedOAuthStateEntry> ConsumeAsync(
        HostedSharedScope scope,
        string? state,
        string? provider,
        string? userId,
        string? redirectUri,
        string? callbackOrigin,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        if (string.IsNullOrWhiteSpace(state) || state.Length > 256 || state.Any(char.IsControl))
        {
            throw new HostedDataException("The OAuth state is invalid.", "oauth_state_invalid");
        }

        var stateHash = SHA256.HashData(Encoding.UTF8.GetBytes(state));
        var normalizedNow = now.ToUniversalTime();

        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        await HostedSharedStateDatabase.AcquireKeyLockAsync(
                session,
                Table,
                verifiedScope,
                Convert.ToHexString(stateHash),
                cancellationToken)
            .ConfigureAwait(false);

        StoredOAuthRow row;
        await using (var select = HostedSharedStateDatabase.Command(session, """
            SELECT provider, user_id, redirect_uri, callback_origin, return_route,
                   nonce, code_verifier, created_at, expires_at, consumed_at
            FROM dbo.hosted_shared_oauth_states
            WHERE scope_kind = @kind AND scope_id = @scope AND state_hash = @hash;
            """))
        {
            HostedIdempotencyStore.AddScope(select, verifiedScope);
            select.Parameters.AddWithValue("@hash", stateHash);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new HostedDataException("The OAuth state is invalid.", "oauth_state_invalid");
            }

            row = new StoredOAuthRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetDateTimeOffset(7),
                reader.GetDateTimeOffset(8),
                reader.IsDBNull(9) ? null : reader.GetDateTimeOffset(9));
        }

        if (row.ConsumedAt is not null)
        {
            throw new HostedDataException(
                "The OAuth state has already been used.",
                "oauth_state_replayed");
        }

        if (row.ExpiresAt <= normalizedNow)
        {
            throw new HostedDataException("The OAuth state has expired.", "oauth_state_expired");
        }

        int changed;
        await using (var update = HostedSharedStateDatabase.Command(session, """
            UPDATE dbo.hosted_shared_oauth_states
            SET consumed_at = @now
            WHERE scope_kind = @kind
              AND scope_id = @scope
              AND state_hash = @hash
              AND consumed_at IS NULL
              AND expires_at > @now;
            """))
        {
            HostedIdempotencyStore.AddScope(update, verifiedScope);
            update.Parameters.AddWithValue("@hash", stateHash);
            update.Parameters.AddWithValue("@now", normalizedNow);
            changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (changed != 1)
        {
            throw new HostedDataException(
                "The OAuth state has already been used.",
                "oauth_state_replayed");
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);

        var expectedProvider = NormalizeProvider(provider);
        var expectedOrigin = NormalizeCallbackOrigin(callbackOrigin);
        var expectedRedirect = RequireAbsoluteUri(redirectUri, "redirect", allowHttp: true);
        if (!string.Equals(row.Provider, expectedProvider, StringComparison.Ordinal)
            || !string.Equals(row.UserId, userId, StringComparison.Ordinal)
            || !string.Equals(row.RedirectUri, expectedRedirect, StringComparison.Ordinal)
            || !string.Equals(row.CallbackOrigin, expectedOrigin, StringComparison.OrdinalIgnoreCase))
        {
            throw new HostedDataException(
                "The OAuth state binding does not match the callback.",
                "oauth_state_binding_mismatch");
        }

        return new HostedOAuthStateEntry(
            row.Provider,
            row.UserId,
            verifiedScope.OrganizationId ?? string.Empty,
            row.RedirectUri,
            row.CallbackOrigin,
            row.ReturnRoute,
            row.Nonce,
            UnprotectVerifier(row.CodeVerifier, stateHash),
            row.CreatedAt,
            row.ExpiresAt);
    }

    public async Task<int> CleanupExpiredAsync(
        HostedSharedScope scope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var verifiedScope = HostedSharedScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        await using var session = await _database.OpenAsync(verifiedScope, cancellationToken)
            .ConfigureAwait(false);
        int deleted;
        await using (var delete = HostedSharedStateDatabase.Command(session, """
            DELETE FROM dbo.hosted_shared_oauth_states
            WHERE scope_kind = @kind AND scope_id = @scope AND expires_at <= @now;
            """))
        {
            HostedIdempotencyStore.AddScope(delete, verifiedScope);
            delete.Parameters.AddWithValue("@now", now.ToUniversalTime());
            deleted = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    private static string NormalizeProvider(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (!ProviderPattern.IsMatch(normalized))
        {
            throw new HostedDataException("The OAuth provider is not valid.", "oauth_state_provider_invalid");
        }

        return normalized;
    }

    private static string NormalizeCallbackOrigin(string? value)
    {
        var normalized = RequireAbsoluteUri(value, "callback origin", allowHttp: true);
        var uri = new Uri(normalized, UriKind.Absolute);
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static string RequireAbsoluteUri(string? value, string name, bool allowHttp)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 1024
            || value.Any(char.IsControl)
            || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (allowHttp
                ? uri.Scheme is not ("https" or "http")
                : uri.Scheme != "https"))
        {
            throw new HostedDataException(
                $"The OAuth {name} must be an absolute URI.",
                "oauth_state_uri_invalid");
        }

        return value.Trim();
    }

    private static string NormalizeReturnRoute(string? value)
    {
        var route = value?.Trim();
        if (string.IsNullOrEmpty(route))
        {
            return "/";
        }

        if (route.Length > 512
            || route.Any(char.IsControl)
            || !route.StartsWith('/')
            || route.StartsWith("//", StringComparison.Ordinal)
            || route.StartsWith("/\\", StringComparison.Ordinal)
            || route.Contains("\r", StringComparison.Ordinal)
            || route.Contains("\n", StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The OAuth return route must be an internal relative route.",
                "oauth_state_route_invalid");
        }

        return route;
    }

    private string ProtectVerifier(string verifier, byte[] stateHash)
    {
        var plaintext = Encoding.ASCII.GetBytes(verifier);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ciphertext = new byte[plaintext.Length];
        try
        {
            using var aes = new AesGcm(_verifierKey, tag.Length);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, stateHash);
            var packed = new byte[nonce.Length + tag.Length + ciphertext.Length];
            Buffer.BlockCopy(nonce, 0, packed, 0, nonce.Length);
            Buffer.BlockCopy(tag, 0, packed, nonce.Length, tag.Length);
            Buffer.BlockCopy(ciphertext, 0, packed, nonce.Length + tag.Length, ciphertext.Length);
            return ProtectedVerifierPrefix + Convert.ToBase64String(packed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private string UnprotectVerifier(string stored, byte[] stateHash)
    {
        if (string.IsNullOrWhiteSpace(stored)
            || !stored.StartsWith(ProtectedVerifierPrefix, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The OAuth state code verifier failed integrity verification.",
                "oauth_state_integrity_failed");
        }

        byte[] packed;
        try
        {
            packed = Convert.FromBase64String(stored[ProtectedVerifierPrefix.Length..]);
        }
        catch (FormatException)
        {
            throw new HostedDataException(
                "The OAuth state code verifier failed integrity verification.",
                "oauth_state_integrity_failed");
        }

        if (packed.Length <= 28)
        {
            throw new HostedDataException(
                "The OAuth state code verifier failed integrity verification.",
                "oauth_state_integrity_failed");
        }

        var nonce = packed.AsSpan(0, 12);
        var tag = packed.AsSpan(12, 16);
        var ciphertext = packed.AsSpan(28);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(_verifierKey, tag.Length);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, stateHash);
            return Encoding.ASCII.GetString(plaintext);
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new HostedDataException(
                "The OAuth state code verifier failed integrity verification.",
                "oauth_state_integrity_failed");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record StoredOAuthRow(
        string Provider,
        string UserId,
        string RedirectUri,
        string CallbackOrigin,
        string ReturnRoute,
        string Nonce,
        string CodeVerifier,
        DateTimeOffset CreatedAt,
        DateTimeOffset ExpiresAt,
        DateTimeOffset? ConsumedAt);
}
