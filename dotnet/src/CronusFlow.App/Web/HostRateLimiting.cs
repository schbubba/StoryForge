using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.Settings;
using CronusFlow.HostedData;

namespace CronusFlow.App.Web;

/// <summary>Settings for the general host API rate limiter.</summary>
public sealed record HostRateLimitOptions
{
    /// <summary>Turn the general host API limiter on or off.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Requests per window for ordinary API requests.</summary>
    public int RequestsPerMinute { get; init; } = 600;

    /// <summary>Requests per window for expensive and streaming operations.</summary>
    public int ExpensiveRequestsPerMinute { get; init; } = 60;

    /// <summary>Concurrent operations event streams for one principal.</summary>
    public int MaxConcurrentStreamsPerPrincipal { get; init; } = 4;

    /// <summary>Fixed window length in seconds.</summary>
    public int WindowSeconds { get; init; } = 60;

    /// <summary>Rejected requests in one key window before an audit and warning are written.</summary>
    public int AuditAfterRejections { get; init; } = 5;

    internal void Validate()
    {
        if (RequestsPerMinute is < 1 or > 100000)
        {
            throw new ArgumentException(
                "Rate limiting RequestsPerMinute must be between 1 and 100000.");
        }

        if (ExpensiveRequestsPerMinute is < 1 or > 100000)
        {
            throw new ArgumentException(
                "Rate limiting ExpensiveRequestsPerMinute must be between 1 and 100000.");
        }

        if (MaxConcurrentStreamsPerPrincipal is < 1 or > 100)
        {
            throw new ArgumentException(
                "Rate limiting MaxConcurrentStreamsPerPrincipal must be between 1 and 100.");
        }

        if (WindowSeconds is < 1 or > 3600)
        {
            throw new ArgumentException(
                "Rate limiting WindowSeconds must be between 1 and 3600.");
        }

        if (AuditAfterRejections is < 1 or > 1000)
        {
            throw new ArgumentException(
                "Rate limiting AuditAfterRejections must be between 1 and 1000.");
        }
    }
}

internal sealed record HostRateLimitDecision(
    bool Allowed,
    bool Expensive,
    string Policy,
    int Limit,
    int RetryAfterSeconds,
    int RejectedCount,
    bool ShouldAudit);

/// <summary>
/// General host API limiter. Keys use the authenticated principal when one is
/// present, or the accepted socket address otherwise. Forwarded headers are
/// never used. Buckets live in memory for this host process.
/// </summary>
internal sealed class HostApiRateLimiter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HostRateLimitOptions _options;
    private readonly AuditTrail? _audit;
    private readonly ILogger? _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _activeStreams = new(StringComparer.Ordinal);
    private readonly IHostedRequestRateLimiter? _hosted;

    public HostApiRateLimiter(
        HostRateLimitOptions options,
        AuditTrail? audit = null,
        ILogger? logger = null,
        Func<DateTimeOffset>? clock = null,
        IHostedRequestRateLimiter? hosted = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        if (options.Enabled)
        {
            options.Validate();
        }

        _audit = audit;
        _logger = logger;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _hosted = hosted;
    }

    /// <summary>True for paths that keep their own explicit policy or are not API calls.</summary>
    public static bool IsExempt(HttpRequest request)
    {
        var path = request.Path.Value ?? "/";
        if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.Equals("/openapi.app.json", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/health/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(
                "/api/operations/integrations/inbound/",
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>True for expensive work and long-lived or large transfers.</summary>
    public static bool IsExpensiveRequest(HttpRequest request)
    {
        var path = (request.Path.Value ?? string.Empty).TrimEnd('/');
        if (HttpMethods.IsPost(request.Method))
        {
            if (path.Equals("/api/runs", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/api/batches", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/uploads", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/exports", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (path.StartsWith("/api/runs/", StringComparison.OrdinalIgnoreCase)
                && (path.EndsWith("/retry", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith("/resume", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith("/cancel", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        if (HttpMethods.IsGet(request.Method))
        {
            if (path.Equals("/api/operations/events/stream", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (path.StartsWith("/api/runs/", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("/events", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (path.StartsWith("/api/artifacts/", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("/content", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (path.StartsWith("/api/exports/", StringComparison.OrdinalIgnoreCase)
                || (path.StartsWith("/api/projects/", StringComparison.OrdinalIgnoreCase)
                    && path.Contains("/uploads/", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    internal HostRateLimitDecision Decide(
        HttpRequest request,
        AuthIdentity? identity,
        DateTimeOffset now)
    {
        if (!_options.Enabled || IsExempt(request))
        {
            return new HostRateLimitDecision(
                true, false, "exempt", 0, 0, 0, false);
        }

        var expensive = IsExpensiveRequest(request);
        var policy = expensive ? "expensive" : "api";
        var limit = expensive
            ? _options.ExpensiveRequestsPerMinute
            : _options.RequestsPerMinute;
        var bucketKey = policy + "|" + PrincipalKey(request, identity);
        var window = TimeSpan.FromSeconds(_options.WindowSeconds);

        lock (_gate)
        {
            if (_buckets.Count > 4096)
            {
                foreach (var stale in _buckets
                             .Where(item => item.Value.Start + window <= now)
                             .Select(item => item.Key)
                             .ToArray())
                {
                    _buckets.Remove(stale);
                }
            }

            if (!_buckets.TryGetValue(bucketKey, out var bucket)
                || bucket.Start + window <= now)
            {
                _buckets[bucketKey] = new Bucket(now);
                return new HostRateLimitDecision(
                    true, expensive, policy, limit, 0, 0, false);
            }

            if (bucket.Count < limit)
            {
                bucket.Count += 1;
                return new HostRateLimitDecision(
                    true, expensive, policy, limit, 0, bucket.Rejected, false);
            }

            bucket.Rejected += 1;
            var shouldAudit =
                !bucket.Audited && bucket.Rejected >= _options.AuditAfterRejections;
            if (shouldAudit)
            {
                bucket.Audited = true;
            }

            var retryAfter = Math.Max(
                1,
                (int)Math.Ceiling((bucket.Start + window - now).TotalSeconds));
            return new HostRateLimitDecision(
                false,
                expensive,
                policy,
                limit,
                retryAfter,
                bucket.Rejected,
                shouldAudit);
        }
    }

    /// <summary>True for the long-lived operations event SSE stream.</summary>
    public static bool IsOperationsEventStream(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && string.Equals(
            (request.Path.Value ?? string.Empty).TrimEnd('/'),
            "/api/operations/events/stream",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns false after writing a 429 problem response when throttled.</summary>
    public async Task<bool> TryAdmitAsync(
        HttpContext context,
        AuthIdentity? identity)
    {
        HostRateLimitDecision decision;
        if (_hosted is not null)
        {
            try
            {
                decision = await _hosted
                    .AcquireAsync(context.Request, identity, _options, _clock(), context.RequestAborted)
                    .ConfigureAwait(false);
            }
            catch (HostedDataException exception)
            {
                await WriteHostedRateLimitErrorAsync(context, exception).ConfigureAwait(false);
                return false;
            }
        }
        else
        {
            decision = Decide(context.Request, identity, _clock());
        }

        if (!decision.Allowed)
        {
            await WriteRejectionAsync(context, identity, decision).ConfigureAwait(false);
            return false;
        }

        if (!_options.Enabled || !IsOperationsEventStream(context.Request))
        {
            return true;
        }

        var streamKey = PrincipalKey(context.Request, identity);
        if (!TryAcquireStream(streamKey))
        {
            var rejection = new HostRateLimitDecision(
                false,
                true,
                "stream",
                _options.MaxConcurrentStreamsPerPrincipal,
                1,
                0,
                false);
            await WriteRejectionAsync(context, identity, rejection).ConfigureAwait(false);
            return false;
        }

        try
        {
            context.Response.OnCompleted(() =>
            {
                ReleaseStream(streamKey);
                return Task.CompletedTask;
            });
        }
        catch
        {
            ReleaseStream(streamKey);
            throw;
        }

        return true;
    }

    private static async Task WriteHostedRateLimitErrorAsync(
        HttpContext context,
        HostedDataException exception)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        var status = exception.Code is "tenant_scope_missing" or "hosted_data_plane_disabled"
            ? StatusCodes.Status403Forbidden
            : StatusCodes.Status503ServiceUnavailable;
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        var traceId = HostTraceContext.Current ?? context.TraceIdentifier;
        var problem = new ProblemDetailsResponseDto(
            "https://storyforge.local/problems/hosted-rate-limit-unavailable",
            "Rate limit unavailable",
            status,
            exception.Code,
            exception.Message,
            traceId);
        await context.Response
            .WriteAsync(JsonSerializer.Serialize(problem, Json), context.RequestAborted)
            .ConfigureAwait(false);
    }

    private async Task WriteRejectionAsync(
        HttpContext context,
        AuthIdentity? identity,
        HostRateLimitDecision decision)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Headers.RetryAfter =
            decision.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        var traceId = HostTraceContext.Current ?? context.TraceIdentifier;
        var problem = new ProblemDetailsResponseDto(
            "https://storyforge.local/problems/host-rate-limited",
            "Too many requests",
            StatusCodes.Status429TooManyRequests,
            "rate_limited",
            "The host API rate limit was exceeded. Retry after the indicated delay.",
            traceId);
        await context.Response
            .WriteAsync(JsonSerializer.Serialize(problem, Json), context.RequestAborted)
            .ConfigureAwait(false);

        if (decision.ShouldAudit)
        {
            RecordSustainedThrottle(context, identity, decision, traceId);
        }
    }

    private bool TryAcquireStream(string streamKey)
    {
        lock (_gate)
        {
            _activeStreams.TryGetValue(streamKey, out var active);
            if (active >= _options.MaxConcurrentStreamsPerPrincipal)
            {
                return false;
            }

            _activeStreams[streamKey] = active + 1;
            return true;
        }
    }

    private void ReleaseStream(string streamKey)
    {
        lock (_gate)
        {
            if (!_activeStreams.TryGetValue(streamKey, out var active))
            {
                return;
            }

            if (active <= 1)
            {
                _activeStreams.Remove(streamKey);
            }
            else
            {
                _activeStreams[streamKey] = active - 1;
            }
        }
    }

    internal static string PrincipalKey(HttpRequest request, AuthIdentity? identity)
    {
        if (identity is not null)
        {
            return string.Join(
                "|",
                "principal",
                identity.PrincipalType,
                identity.UserId,
                identity.ServiceIdentityId ?? "-",
                identity.AgentId ?? "-");
        }

        // Forwarded headers are not trusted. The accepted socket address is the
        // only unauthenticated client identity available to the host.
        var address = request.HttpContext.Connection.RemoteIpAddress;
        return "address|" + (address is null ? "unknown" : address.ToString());
    }

    private void RecordSustainedThrottle(
        HttpContext context,
        AuthIdentity? identity,
        HostRateLimitDecision decision,
        string traceId)
    {
        var actorType = identity is null
            ? "anonymous"
            : identity.AgentId is not null
                ? "agent"
                : identity.PrincipalType == RbacPrincipal.ServiceType
                    || identity.Kind is "token" or "service-token"
                    ? "service"
                    : "human";
        var actorName = identity?.Actor?.Trim() ?? "anonymous";
        if (actorName.Length > 128)
        {
            actorName = actorName[..128];
        }

        var routeGroup = RouteGroup(context.Request.Path.Value);
        var metadata = JsonSerializer.SerializeToElement(
            new
            {
                policy = decision.Policy,
                limit = decision.Limit,
                windowSeconds = _options.WindowSeconds,
                retryAfterSeconds = decision.RetryAfterSeconds,
                rejectedCount = decision.RejectedCount,
                method = context.Request.Method.ToUpperInvariant(),
                routeGroup,
                principalKind = identity?.PrincipalType ?? "anonymous",
            },
            AuditContract.Json);
        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "rate_limit.exceeded",
            "system",
            _clock(),
            "denied",
            "warning",
            new AuditActorRef(actorType, null, actorName),
            null,
            null,
            "request_throttled",
            "Host API request rate limit exceeded.",
            metadata,
            new AuditSourceRef(
                AuditService.HostProducer,
                RequestId: traceId));
        _audit?.RecordBestEffort(submission);
        _logger?.LogWarning(
            "Host API rate limit exceeded for policy {Policy} with limit {Limit} per {WindowSeconds}s; rejected {RejectedCount} request(s) in the window.",
            decision.Policy,
            decision.Limit,
            _options.WindowSeconds,
            decision.RejectedCount);
    }

    private static string RouteGroup(string? path)
    {
        var value = (path ?? string.Empty).ToLowerInvariant();
        foreach (var prefix in new[]
                 {
                     "/api/runs",
                     "/api/batches",
                     "/api/projects",
                     "/api/artifacts",
                     "/api/exports",
                     "/api/auth",
                     "/api/operations",
                     "/api/settings",
                     "/api/organizations",
                     "/api/workflows",
                     "/api/audit",
                 })
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
            {
                return prefix[5..];
            }
        }

        return "api";
    }

    private sealed class Bucket(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;

        public int Count { get; set; } = 1;

        public int Rejected { get; set; }

        public bool Audited { get; set; }
    }
}
