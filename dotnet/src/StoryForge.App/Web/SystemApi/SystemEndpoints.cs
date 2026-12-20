using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.SystemApi;

/// <summary>Health, readiness and info routes, plus the request-id and idempotency rules.</summary>
internal static class SystemEndpoints
{
    private const string RequestIdHeader = "X-Request-Id";
    private const string IdempotencyHeader = "Idempotency-Key";
    private const string ReplayHeader = "Idempotency-Replayed";
    internal const string RunCreatedItem = "storyforge.run-created";
    private const int MaxRequestIdLength = 128;
    private const int MaxKeyLength = 128;

    public static void Map(WebApplication app, SystemService system)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(system);

        app.MapGet("/api/health", () => Results.Ok(system.Health()));

        app.MapGet(
                "/api/health/ready",
                async (CancellationToken cancellationToken) =>
                    Results.Ok(await system.ReadyAsync(cancellationToken)))
            .WithMetadata(new RequiredScope("read"));

        app.MapGet(
            "/api/health/ready/summary",
            async (CancellationToken cancellationToken) =>
                Results.Ok(await system.ReadySummaryAsync(cancellationToken)));

        app.MapGet("/api/info", () => Results.Ok(system.Info()));
    }

    /// <summary>
    /// Adds X-Request-Id to every response. The host echoes a valid incoming
    /// value and creates one otherwise. Call this before the other middleware.
    /// </summary>
    public static void UseRequestId(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Use(async (context, next) =>
        {
            var incoming = context.Request.Headers[RequestIdHeader].ToString();
            var id = IsValidRequestId(incoming) ? incoming : Guid.NewGuid().ToString("N");
            context.TraceIdentifier = id;
            var previous = HostTraceContext.Current;
            HostTraceContext.Current = id;
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[RequestIdHeader] = id;
                return Task.CompletedTask;
            });
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                HostTraceContext.Current = previous;
            }
        });
    }

    /// <summary>
    /// Replays the stored response for a repeated Idempotency-Key on a run
    /// start or project creation. Call this after the auth gate, so a replay
    /// cannot skip authentication.
    /// </summary>
    public static void UseIdempotency(WebApplication app, IdempotencyStore store)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);

        app.Use(async (context, next) =>
        {
            if (!IsIdempotentRequest(context.Request))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var key = context.Request.Headers[IdempotencyHeader].ToString();
            if (!IsValidKey(key))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            context.Request.EnableBuffering();
            byte[] body;
            using (var buffer = new MemoryStream())
            {
                await context.Request.Body
                    .CopyToAsync(buffer, context.RequestAborted)
                    .ConfigureAwait(false);
                body = buffer.ToArray();
            }

            context.Request.Body.Position = 0;
            var fingerprint = IdempotencyStore.Fingerprint(
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                body);

            // One key at a time: a double click waits here, then replays.
            using var gate = await store
                .LockAsync(key, context.RequestAborted)
                .ConfigureAwait(false);

            if (store.TryGet(key, out var stored))
            {
                if (!string.Equals(stored.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    await WriteJsonAsync(
                            context,
                            StatusCodes.Status409Conflict,
                            new WorkflowErrorResponseDto(
                                "This Idempotency-Key was used for a different request.",
                                []))
                        .ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = stored.StatusCode;
                if (!string.IsNullOrWhiteSpace(stored.ContentType))
                {
                    context.Response.ContentType = stored.ContentType;
                }

                if (!string.IsNullOrWhiteSpace(stored.Location))
                {
                    context.Response.Headers.Location = stored.Location;
                }

                context.Response.Headers[ReplayHeader] = "true";
                await context.Response.Body
                    .WriteAsync(stored.Body, context.RequestAborted)
                    .ConfigureAwait(false);
                return;
            }

            var original = context.Response.Body;
            using var capture = new MemoryStream();
            context.Response.Body = capture;
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                context.Response.Body = original;
            }

            var bytes = capture.ToArray();
            // A failed request is safe to retry unless it already created a run.
            if (context.Response.StatusCode < 500
                || context.Items.ContainsKey(RunCreatedItem))
            {
                store.Store(
                    key,
                    fingerprint,
                    context.Response.StatusCode,
                    context.Response.ContentType,
                    context.Response.Headers.Location.ToString(),
                    bytes);
            }

            if (bytes.Length > 0)
            {
                await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
            }
        });
    }

    private static bool IsIdempotentRequest(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        && (string.Equals(request.Path.Value, "/api/runs", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.Path.Value, "/api/projects", StringComparison.OrdinalIgnoreCase));

    private static bool IsValidRequestId(string value) =>
        value.Length is >= 1 and <= MaxRequestIdLength
        && value.All(IsIdChar);

    private static bool IsValidKey(string value) =>
        value.Length is >= 1 and <= MaxKeyLength
        && value.All(IsIdChar);

    private static bool IsIdChar(char value) =>
        char.IsAsciiLetterOrDigit(value) || value is '.' or '_' or '-' or ':';

    private static async Task WriteJsonAsync(HttpContext context, int statusCode, object body)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response
            .WriteAsync(JsonSerializer.Serialize(body), context.RequestAborted)
            .ConfigureAwait(false);
    }
}
