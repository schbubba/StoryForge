using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;

namespace StoryForge.App.Web.Operations;

/// <summary>The organization scope resolved for an operations request.</summary>
internal sealed record OperationsScope(string OrganizationId, RbacPrincipal Principal);

/// <summary>
/// Shared organization isolation, permission, error and idempotency conventions
/// for operations routes. Handlers never accept an owning organization id from
/// the client; the active caller or bound service identity decides it.
/// </summary>
internal static class OperationsEndpointSupport
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 128;

    public static bool TryResolveScope(
        HttpContext context,
        RbacService rbac,
        string permission,
        out OperationsScope scope,
        out IResult? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        scope = null!;
        error = null;

        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            error = OperationsProblems.Unauthorized(context);
            return false;
        }

        var principal = RbacPrincipal.From(identity);
        if (!rbac.IsActive(principal))
        {
            error = OperationsProblems.Forbidden(context);
            return false;
        }

        var organizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null || !rbac.HasAnyPermission(principal, permission))
        {
            error = OperationsProblems.Forbidden(context);
            return false;
        }

        scope = new OperationsScope(organizationId, principal);
        return true;
    }

    /// <summary>
    /// Returns 404 when a stored resource is missing or belongs to another
    /// organization, so cross-organization ids never disclose existence.
    /// </summary>
    public static IResult? EnsureOwned(
        HttpContext context,
        OperationsScope scope,
        string? resourceOrganizationId,
        string resourceType,
        string resourceId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceType);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        if (string.IsNullOrWhiteSpace(resourceOrganizationId)
            || !string.Equals(
                resourceOrganizationId,
                scope.OrganizationId,
                StringComparison.Ordinal))
        {
            return OperationsProblems.NotFound(context, resourceType, resourceId);
        }

        return null;
    }

    public static IResult? RequireIdempotencyKey(HttpContext context, out string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        key = context.Request.Headers[IdempotencyHeader].ToString();
        if (IsValidIdempotencyKey(key))
        {
            return null;
        }

        key = string.Empty;
        return OperationsProblems.BadRequest(
            context,
            "operations.idempotency-key-required",
            "A valid Idempotency-Key header is required.");
    }

    public static string Fingerprint(HttpRequest request, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(body);
        return IdempotencyStore.Fingerprint(
            request.Method,
            request.Path.Value ?? string.Empty,
            body);
    }

    private static bool IsValidIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdempotencyKeyLength)
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':');
    }
}
