using CronusFlow.App.Security;
using CronusFlow.HostedData;
using CronusFlow.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>
/// Establishes one explicit <see cref="TenantContextScope"/> for a request from
/// the verified hosted customer session. It runs before rate limiting,
/// idempotency and endpoints so hosted upload, idempotency, rate-limit, secret,
/// export and object paths use the same server-verified tenant. Routes outside
/// the hosted session path never get a guessed context.
/// </summary>
internal static class HostedTenantContextMiddleware
{
    public const string AccountHeader = "X-CronusFlow-Account-Id";
    public const string OrganizationHeader = "X-CronusFlow-Organization-Id";

    public static void Use(
        WebApplication app,
        HostedIdentityHost identity,
        HostedDataPlaneHost host,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(host);

        var clock = time ?? TimeProvider.System;
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (!host.Enabled
                || path.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var objectPath = path.StartsWith("/objects/", StringComparison.OrdinalIgnoreCase);
            var requiredPath = objectPath
                || path.StartsWith("/api/internal/hosted/", StringComparison.OrdinalIgnoreCase);
            if (!HostedIdentityHost.HasCustomerSession(context))
            {
                if (requiredPath)
                {
                    await WriteErrorAsync(
                            context,
                            StatusCodes.Status401Unauthorized,
                            "hosted_session_required",
                            "A hosted customer session is required.")
                        .ConfigureAwait(false);
                    return;
                }

                await next(context).ConfigureAwait(false);
                return;
            }

            string? accountId = null;
            string? organizationId = null;
            if (objectPath)
            {
                var signedUrl =
                    $"{context.Request.Scheme}://{context.Request.Host}{context.Request.Path}{context.Request.QueryString}";
                if (!host.TryResolveSignedObjectScope(signedUrl, clock.GetUtcNow(), out var signedScope))
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }

                accountId = signedScope.AccountId;
                organizationId = signedScope.OrganizationId;
            }
            else
            {
                accountId = HeaderOrNull(context, AccountHeader);
                organizationId = HeaderOrNull(context, OrganizationHeader);
            }

            try
            {
                var requireCsrf = !IsSafeMethod(context.Request.Method);
                var tenant = await identity.ResolveCustomerTenantAsync(
                        context,
                        accountId,
                        organizationId,
                        requireCsrf,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                // Expose a real local RBAC identity for the verified hosted
                // user. The network gate accepts this identity without a second
                // login, and RbacAccess still enforces route permissions.
                context.Items["storivara.identity"] = new AuthIdentity(
                    Actor: tenant.PrincipalId,
                    Scopes: SecurityService.AllScopes,
                    Kind: "user",
                    SessionId: null,
                    CsrfHash: null,
                    UserId: tenant.PrincipalId,
                    DisplayName: tenant.PrincipalId,
                    PrincipalType: RbacPrincipal.HumanType,
                    OrganizationId: tenant.OrganizationId);
                context.Items[HostedIdentityHost.VerifiedContextKey] = true;

                using var scope = TenantContextScope.Begin(tenant);
                await next(context).ConfigureAwait(false);
            }
            catch (HostedIdentityException exception)
            {
                await WriteErrorAsync(
                        context,
                        exception.StatusCode,
                        exception.Code,
                        exception.Message)
                    .ConfigureAwait(false);
            }
            catch (HostedDataException exception)
            {
                await WriteErrorAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        exception.Code,
                        exception.Message)
                    .ConfigureAwait(false);
            }
        });
    }

    private static string? HeaderOrNull(HttpContext context, string name)
    {
        var value = context.Request.Headers[name].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method)
        || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method)
        || HttpMethods.IsTrace(method);

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message)
    {
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(new { error = message, code })
            .ConfigureAwait(false);
    }
}
