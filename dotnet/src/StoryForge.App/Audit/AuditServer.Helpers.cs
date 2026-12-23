using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

internal static partial class AuditServer
{
    private static (string TokenId, string Token) EnsureRuntimeProducer(
        AuditTokenStore tokenStore,
        string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "audit-runtime-token.json");
        if (File.Exists(path))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                var tokenId = root.TryGetProperty("tokenId", out var id)
                    ? id.GetString()
                    : null;
                var token = root.TryGetProperty("token", out var value)
                    ? value.GetString()
                    : null;
                if (!string.IsNullOrWhiteSpace(tokenId)
                    && !string.IsNullOrWhiteSpace(token))
                {
                    var existing = tokenStore.Find(tokenId, token);
                    if (existing is not null
                        && existing.Name == "workflow-runtime"
                        && existing.Role == "producer")
                    {
                        return (tokenId, token);
                    }
                }
            }
            catch (Exception exception) when (
                exception is JsonException or IOException or UnauthorizedAccessException)
            {
                // A damaged token file is replaced below.
            }
        }

        tokenStore.RevokeByName("workflow-runtime");
        var created = tokenStore.Create("workflow-runtime", "producer");
        return created;
    }

    private static string WriteRuntimeTokenFile(
        string dataDirectory,
        (string TokenId, string Token) runtime)
    {
        var path = Path.Combine(dataDirectory, "audit-runtime-token.json");
        var temporary = path + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(
                new
                {
                    tokenId = runtime.TokenId,
                    token = runtime.Token,
                    service = "workflow-runtime",
                },
                Json));
        File.Move(temporary, path, overwrite: true);
        HostPermissions.RestrictFile(path);
        return path;
    }

    private static string WriteDiscoveryFile(
        string dataDirectory,
        Uri address,
        string tokenFile,
        Uri? remoteBaseAddress = null)
    {
        var path = Path.Combine(dataDirectory, "audit-service.json");
        var temporary = path + ".tmp";
        var remote = remoteBaseAddress is null
            ? null
            : (Uri?)NormalizeBaseAddress(remoteBaseAddress);
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(
                new
                {
                    url = (remote ?? new Uri(address, "v1/")).ToString(),
                    contract = AuditContract.Contract,
                    schemaVersion = AuditContract.SchemaVersion,
                    tokenFile = Path.GetFileName(tokenFile),
                },
                Json));
        File.Move(temporary, path, overwrite: true);
        HostPermissions.RestrictFile(path);
        return path;
    }

    private static Task<AuthCheck> AuthorizeAsync(
        HttpContext context,
        AuditTokenStore tokenStore,
        AuditService service,
        string[] allowedRoles)
    {
        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? header[7..].Trim()
            : null;
        AuditTokenIdentity? identity;
        try
        {
            identity = tokenStore.Authenticate(token);
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new AuthCheck(
                null,
                Error(503, "audit_unavailable", "The audit store is not available.")));
        }

        if (identity is null)
        {
            TryRecordAuthFailure(context, service, token is not null);
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return Task.FromResult(new AuthCheck(
                null,
                Error(401, "unauthorized", "A valid audit service token is required.")));
        }

        if (!RoleAllows(identity.Role, allowedRoles))
        {
            TryRecordAuthFailure(context, service, true);
            return Task.FromResult(new AuthCheck(
                null,
                Error(
                    403,
                    "forbidden",
                    "The audit service token does not grant this operation.")));
        }

        return Task.FromResult(new AuthCheck(identity, null));
    }

    private sealed record AuthCheck(AuditTokenIdentity? Identity, IResult? Error);

    private static bool IsRemoteRouteAllowed(HttpRequest request)
    {
        var path = request.Path.Value;
        if (HttpMethods.IsGet(request.Method))
        {
            return string.Equals(path, "/v1/health", StringComparison.Ordinal);
        }

        if (HttpMethods.IsPost(request.Method))
        {
            return string.Equals(path, "/v1/events", StringComparison.Ordinal)
                || string.Equals(path, "/v1/events/preflight", StringComparison.Ordinal);
        }

        return false;
    }

    private static bool RoleAllows(string actual, string[] allowed) =>
        allowed.Contains(actual, StringComparer.Ordinal)
        || (actual == "admin" && allowed.Length > 0);

    private static void TryRecordAuthFailure(
        HttpContext context,
        AuditService service,
        bool hadToken)
    {
        try
        {
            service.Record(
                new AuditEventSubmission(
                    AuditContract.SchemaVersion,
                    null,
                    "audit.service.auth",
                    "authentication",
                    DateTimeOffset.UtcNow,
                    "denied",
                    "warning",
                    new AuditActorRef("anonymous", null, "anonymous"),
                    null,
                    new AuditTargetRef(
                        "audit_api",
                        AuditQueryParser.Bound(context.Request.Path.Value, 200)),
                    "authenticate",
                    null,
                    JsonSerializer.SerializeToElement(
                        new
                        {
                            method = AuditQueryParser.Bound(context.Request.Method, 16),
                            path = AuditQueryParser.Bound(
                                context.Request.Path.Value,
                                200),
                            hadToken,
                        },
                        Json),
                    new AuditSourceRef(
                        "storyforge-host",
                        null,
                        null,
                        null,
                        null,
                        null,
                        AuditQueryParser.Bound(RemoteAddress(context), 128))),
                "storyforge-host",
                out _);
        }
        catch (Exception)
        {
            // An authentication failure must still be an authentication answer.
        }
    }

    private static void RecordAccess(
        AuditService service,
        HttpContext context,
        AuditTokenIdentity identity,
        string eventType,
        string category,
        string action,
        object metadata)
    {
        try
        {
            // The service token is the authenticated identity. Client-supplied
            // actor headers are not trusted because a reader token could forge them.
            var actor = new AuditActorRef("service", identity.TokenId, identity.Name);
            service.Record(
                new AuditEventSubmission(
                    AuditContract.SchemaVersion,
                    null,
                    eventType,
                    category,
                    DateTimeOffset.UtcNow,
                    "success",
                    "info",
                    actor,
                    null,
                    new AuditTargetRef("audit_events", null),
                    action,
                    null,
                    JsonSerializer.SerializeToElement(metadata, Json),
                    new AuditSourceRef(
                        "storyforge-host",
                        null,
                        identity.Name,
                        null,
                        AuditQueryParser.Bound(context.Request.Headers["X-Request-Id"].ToString(), 128),
                        AuditQueryParser.Bound(context.Request.Headers["X-Correlation-Id"].ToString(), 128),
                        AuditQueryParser.Bound(context.Connection.RemoteIpAddress?.ToString(), 128))),
                "storyforge-host",
                out _);
        }
        catch (Exception)
        {
            // The read result stands; the failed access record is logged by the host.
        }
    }

    private static bool TryParseQuery(
        IQueryCollection values,
        int defaultLimit,
        int maxLimit,
        out AuditQuery? query,
        out string? error)
    {
        query = null;
        error = null;
        var limit = defaultLimit;
        var limitText = values["limit"].ToString();
        if (!string.IsNullOrWhiteSpace(limitText)
            && !int.TryParse(limitText, out limit))
        {
            error = $"limit must be between 1 and {maxLimit}.";
            return false;
        }

        long? after = null;
        var afterText = values["after"].ToString();
        if (!string.IsNullOrWhiteSpace(afterText))
        {
            if (!long.TryParse(afterText, out var parsed))
            {
                error = "after must be a non-negative sequence number.";
                return false;
            }

            after = parsed;
        }

        return AuditQueryParser.TryBuild(
            values["eventType"],
            values["category"],
            values["actorId"],
            values["actorName"],
            values["targetType"],
            values["targetId"],
            values["outcome"],
            values["from"],
            values["to"],
            after,
            limit,
            maxLimit,
            out query,
            out error);
    }

    private static IResult Error(int statusCode, string code, string message) =>
        Results.Json(
            new { error = new { code, message } },
            Json,
            statusCode: statusCode);

    private static async Task WriteError(
        HttpContext context,
        int statusCode,
        string code,
        string message)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(
                JsonSerializer.Serialize(
                    new { error = new { code, message } },
                    Json))
            .ConfigureAwait(false);
    }

    private static Uri NormalizeBaseAddress(Uri value)
    {
        var builder = new UriBuilder(value)
        {
            Path = "/v1/",
            Query = string.Empty,
            Fragment = string.Empty,
        };
        return builder.Uri;
    }

    private static bool IsConfiguredRemoteHost(string? value, Uri publicBaseAddress)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Contains('@')
            || value.Contains('/')
            || value.Contains('?')
            || value.Contains('#'))
        {
            return false;
        }

        return string.Equals(
            value,
            publicBaseAddress.Authority,
            StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                value,
                publicBaseAddress.Host,
                StringComparison.OrdinalIgnoreCase)
                && publicBaseAddress.IsDefaultPort
                && !value.Contains(':');
    }

    private static bool IsLoopbackHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Contains('@')
            || value.Contains('/')
            || value.Contains('?')
            || value.Contains('#'))
        {
            return false;
        }

        var host = value;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close < 0)
            {
                return false;
            }

            host = value[1..close];
        }
        else
        {
            var colon = value.LastIndexOf(':');
            if (colon >= 0)
            {
                host = value[..colon];
            }
        }

        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host == "127.0.0.1"
            || host == "::1";
    }

    private static string? RemoteAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString();

    private static Uri BoundAddress(WebApplication app)
    {
        var addresses = app.Services
            .GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()
            ?.Addresses;
        var value = addresses?.FirstOrDefault()
            ?? throw new InvalidOperationException("The audit API has no bound address.");
        return new Uri(value.EndsWith('/') ? value : value + "/");
    }
}
