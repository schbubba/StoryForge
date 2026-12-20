using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Mcp;

/// <summary>
/// Host MCP resource endpoint. Authenticates OAuth MCP tokens, creates a
/// short-lived API delegation for each call, and relays the request to the
/// loopback Python adapter bridge.
/// </summary>
internal static class McpEndpoints
{
    public const string ProtocolVersion = "2026-07-28";

    public static void Map(
        WebApplication app,
        OAuthService oauth,
        McpBridgeRuntime bridgeRuntime,
        TimeSpan requestTimeout,
        long maxRequestBodyBytes,
        int rateLimitPerMinute)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(oauth);
        ArgumentNullException.ThrowIfNull(bridgeRuntime);

        var limiter = new FixedWindowRateLimiter();
        app.MapMethods(
            "/mcp",
            ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"],
            (Delegate)((HttpContext context) => HandleAsync(
                context,
                oauth,
                bridgeRuntime,
                limiter,
                requestTimeout,
                maxRequestBodyBytes,
                rateLimitPerMinute)));
    }

    private static async Task<IResult> HandleAsync(
        HttpContext context,
        OAuthService oauth,
        McpBridgeRuntime bridgeRuntime,
        FixedWindowRateLimiter limiter,
        TimeSpan requestTimeout,
        long maxRequestBodyBytes,
        int rateLimitPerMinute)
    {
        var auth = oauth.AuthenticateMcp(context);
        if (auth.Identity is null || auth.Token is null)
        {
            var metadata = oauth.ResourceMetadataUrl(context);
            var tokenError = auth.Error is "invalid_token"
                or "expired_token"
                or "revoked_token"
                or "wrong_audience"
                or "inactive_principal"
                ? "invalid_token"
                : null;
            context.Response.Headers["WWW-Authenticate"] = tokenError is null
                ? $"Bearer resource_metadata=\"{metadata}\""
                : $"Bearer error=\"{tokenError}\", resource_metadata=\"{metadata}\"";
            oauth.RecordMcpRequest(
                context,
                null,
                null,
                "denied",
                StatusCodes.Status401Unauthorized,
                auth.Error);
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        context.Response.Headers["MCP-Protocol-Version"] = ProtocolVersion;
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            oauth.RequireAuditAvailable();
        }
        catch (AuditUnavailableException)
        {
            return Results.Json(
                new
                {
                    jsonrpc = "2.0",
                    id = (string?)null,
                    error = new
                    {
                        code = -32000,
                        message = "The audit store is not available; the request was refused.",
                    },
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.Headers.Allow = "POST";
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status405MethodNotAllowed,
                -32600,
                "Only POST is supported on /mcp.",
                "method_not_allowed");
        }

        var protocol = context.Request.Headers["MCP-Protocol-Version"].ToString().Trim();
        if (!string.Equals(protocol, ProtocolVersion, StringComparison.Ordinal))
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status400BadRequest,
                -32600,
                $"MCP-Protocol-Version {ProtocolVersion} is required.",
                "invalid_protocol_version");
        }

        var accept = string.Join(",", context.Request.Headers.Accept.ToArray());
        if (!AcceptsMediaType(accept, "application/json")
            || !AcceptsMediaType(accept, "text/event-stream"))
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status406NotAcceptable,
                -32600,
                "Accept must include application/json and text/event-stream.",
                "not_acceptable");
        }

        if (!IsJsonContentType(context.Request.ContentType))
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status415UnsupportedMediaType,
                -32600,
                "Content-Type must be application/json.",
                "unsupported_media_type");
        }

        var remote = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!limiter.TryAcquire(
                auth.Token.TokenId + "|" + remote,
                rateLimitPerMinute,
                DateTimeOffset.UtcNow))
        {
            context.Response.Headers.RetryAfter = "60";
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status429TooManyRequests,
                -32000,
                "MCP request rate limit exceeded.",
                "rate_limited");
        }

        if (context.Request.ContentLength is > 0
            && context.Request.ContentLength > maxRequestBodyBytes)
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status413PayloadTooLarge,
                -32600,
                "The MCP request body is too large.",
                "body_too_large");
        }

        byte[] body;
        try
        {
            var read = await ReadBodyAsync(
                context.Request.Body,
                maxRequestBodyBytes,
                context.RequestAborted);
            if (read is null)
            {
                return Deny(
                    context,
                    oauth,
                    auth,
                    StatusCodes.Status413PayloadTooLarge,
                    -32600,
                    "The MCP request body is too large.",
                    "body_too_large");
            }

            body = read;
        }
        catch (IOException)
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status400BadRequest,
                -32700,
                "The MCP request body could not be read.",
                "invalid_body");
        }

        if (body.Length == 0)
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status400BadRequest,
                -32700,
                "The MCP request body is empty.",
                "invalid_body");
        }

        var bridge = bridgeRuntime.Bridge;
        if (bridge is null)
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status503ServiceUnavailable,
                -32000,
                "The MCP adapter bridge is unavailable.",
                "bridge_unavailable");
        }

        var delegation = oauth.CreateDelegation(auth.Token, auth.Identity);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted);
        timeout.CancelAfter(requestTimeout);
        try
        {
            var headers = ForwardedHeaders(context.Request.Headers);
            await using var response = await bridge.ForwardAsync(
                new McpBridgeRequest(
                    body,
                    context.Request.ContentType ?? "application/json",
                    headers,
                    delegation.Token),
                timeout.Token);

            context.Response.StatusCode = response.StatusCode;
            if (!string.IsNullOrWhiteSpace(response.ContentType))
            {
                context.Response.ContentType = response.ContentType;
            }

            foreach (var header in response.Headers)
            {
                context.Response.Headers[header.Key] = header.Value;
            }

            var buffer = new byte[8192];
            while (true)
            {
                var count = await response.Body.ReadAsync(
                    buffer.AsMemory(),
                    timeout.Token);
                if (count == 0)
                {
                    break;
                }

                await context.Response.Body.WriteAsync(
                    buffer.AsMemory(0, count),
                    context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }

            oauth.RecordMcpRequest(
                context,
                auth.Identity,
                auth.Token,
                response.StatusCode < 400 ? "success" : "denied",
                response.StatusCode);
            return Results.Empty;
        }
        catch (McpBridgeUnavailableException)
        {
            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status503ServiceUnavailable,
                -32000,
                "The MCP adapter bridge is unavailable.",
                "bridge_unavailable");
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            if (context.Response.HasStarted)
            {
                return Results.Empty;
            }

            return Deny(
                context,
                oauth,
                auth,
                StatusCodes.Status504GatewayTimeout,
                -32000,
                "The MCP adapter bridge timed out.",
                "bridge_timeout");
        }
        catch (IOException) when (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        finally
        {
            oauth.RevokeDelegation(delegation.DelegationId);
        }
    }

    private static IResult Deny(
        HttpContext context,
        OAuthService oauth,
        McpAuthResult auth,
        int status,
        int code,
        string message,
        string reason)
    {
        oauth.RecordMcpRequest(
            context,
            auth.Identity,
            auth.Token,
            "denied",
            status,
            reason);
        return Results.Json(
            new
            {
                jsonrpc = "2.0",
                id = (string?)null,
                error = new { code, message },
            },
            statusCode: status);
    }

    private static Dictionary<string, string> ForwardedHeaders(IHeaderDictionary headers)
    {
        var forwarded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers)
        {
            if (string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Cookie", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Origin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Connection", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(header.Key, "Accept", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "MCP-Protocol-Version", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Last-Event-ID", StringComparison.OrdinalIgnoreCase)
                || header.Key.StartsWith("Mcp-", StringComparison.OrdinalIgnoreCase))
            {
                forwarded[header.Key] = header.Value.ToString();
            }
        }

        return forwarded;
    }

    private static bool AcceptsMediaType(string header, string mediaType)
    {
        foreach (var part in header.Split(','))
        {
            var candidate = part.Split(';', 2)[0].Trim();
            if (string.Equals(candidate, mediaType, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate, "*/*", StringComparison.Ordinal)
                || string.Equals(candidate, "application/*", StringComparison.OrdinalIgnoreCase)
                    && mediaType.StartsWith("application/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';', 2)[0].Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<byte[]?> ReadBodyAsync(
        Stream stream,
        long limit,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (count == 0)
            {
                return buffer.ToArray();
            }

            if (buffer.Length + count > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, count);
        }
    }

    private sealed class FixedWindowRateLimiter
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);

        public bool TryAcquire(string key, int limit, DateTimeOffset now)
        {
            if (limit <= 0)
            {
                return true;
            }

            lock (_gate)
            {
                if (_windows.Count > 2048)
                {
                    foreach (var stale in _windows
                                 .Where(item => item.Value.Start.AddMinutes(1) <= now)
                                 .Select(item => item.Key)
                                 .ToArray())
                    {
                        _windows.Remove(stale);
                    }
                }

                if (!_windows.TryGetValue(key, out var window)
                    || window.Start.AddMinutes(1) <= now)
                {
                    _windows[key] = new Window(now, 1);
                    return true;
                }

                if (window.Count >= limit)
                {
                    return false;
                }

                _windows[key] = window with { Count = window.Count + 1 };
                return true;
            }
        }

        private sealed record Window(DateTimeOffset Start, int Count);
    }
}
