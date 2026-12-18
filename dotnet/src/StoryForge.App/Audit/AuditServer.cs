using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;

namespace StoryForge.App.Audit;

internal sealed record AuditServerTokenSet(
    string ProducerToken,
    string ReaderToken,
    string ExporterToken,
    string AdminToken,
    string RuntimeProducerToken,
    string RuntimeTokenFile,
    string DiscoveryFile);

internal sealed class AuditServerHandle : IAsyncDisposable
{
    private readonly WebApplication _app;

    internal AuditServerHandle(
        WebApplication app,
        Uri baseAddress,
        AuditService service,
        AuditServerTokenSet tokens)
    {
        _app = app;
        BaseAddress = baseAddress;
        Service = service;
        Tokens = tokens;
    }

    public Uri BaseAddress { get; }

    internal AuditService Service { get; }

    internal AuditServerTokenSet Tokens { get; }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Dedicated audit API on a loopback listener. It runs as an independently
/// isolated component in the host process in the initial local deployment; the
/// interface and database are separate so it can move to its own process later.
/// </summary>
internal static class AuditServer
{
    private static readonly JsonSerializerOptions Json = AuditContract.Json;

    public static async Task<AuditServerHandle> StartAsync(
        string dataDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        var databasePath = Path.Combine(dataDirectory, "audit.db");
        var store = new AuditStore(databasePath);
        HostPermissions.RestrictFile(databasePath);
        var service = new AuditService(store);
        var tokenStore = new AuditTokenStore(databasePath);

        foreach (var name in new[]
                 {
                     "storyforge-host",
                     "host-reader",
                     "host-exporter",
                     "host-admin",
                 })
        {
            tokenStore.RevokeByName(name);
        }

        var producer = tokenStore.Create("storyforge-host", "producer");
        var reader = tokenStore.Create("host-reader", "reader");
        var exporter = tokenStore.Create("host-exporter", "exporter");
        var admin = tokenStore.Create("host-admin", "admin");
        var runtime = EnsureRuntimeProducer(tokenStore, dataDirectory);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(AuditServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
            kestrel.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            if (!IsLoopbackHost(context.Request.Host.Value))
            {
                await WriteError(
                        context,
                        400,
                        "invalid_host",
                        "The audit API accepts only a loopback Host header.")
                    .ConfigureAwait(false);
                return;
            }

            if (!string.IsNullOrEmpty(context.Request.Headers.Origin.ToString()))
            {
                await WriteError(
                        context,
                        403,
                        "cross_origin",
                        "The audit API does not accept browser cross-origin requests.")
                    .ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });

        app.MapGet("/v1/health", () => Results.Ok(new
        {
            status = "healthy",
            service = AuditContract.ServiceName,
            contract = AuditContract.Contract,
            schemaVersion = AuditContract.SchemaVersion,
        }));

        app.MapPost("/v1/events/preflight", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["producer", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            AuditEventSubmission? submission;
            try
            {
                submission = await JsonSerializer.DeserializeAsync<AuditEventSubmission>(
                        context.Request.Body,
                        Json,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error(400, "invalid_json", "The event body is not valid JSON.");
            }

            if (submission is null)
            {
                return Error(400, "invalid_json", "An event body is required.");
            }

            try
            {
                service.Validate(submission, auth.Identity!.Name);
                return Results.NoContent();
            }
            catch (AuditRequestException exception)
            {
                return Error(exception.StatusCode, exception.Code, exception.Message);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapPost("/v1/events", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["producer", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            AuditEventSubmission? submission;
            try
            {
                submission = await JsonSerializer.DeserializeAsync<AuditEventSubmission>(
                        context.Request.Body,
                        Json,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error(400, "invalid_json", "The event body is not valid JSON.");
            }

            if (submission is null)
            {
                return Error(400, "invalid_json", "An event body is required.");
            }

            try
            {
                var record = service.Record(submission, identity.Name, out var duplicate);
                return Results.Json(
                    record,
                    Json,
                    statusCode: duplicate ? 200 : 201);
            }
            catch (AuditRequestException exception)
            {
                return Error(exception.StatusCode, exception.Code, exception.Message);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/events", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["reader", "exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            if (!TryParseQuery(context.Request.Query, 50, 200, out var query, out var error))
            {
                return Error(400, "invalid_query", error!);
            }

            try
            {
                var response = service.Query(query!);
                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.query",
                    "data_access",
                    "query",
                    new
                    {
                        filters = AuditQueryParser.Filters(query!),
                        returned = response.Count,
                    });
                return Results.Json(response, Json);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/events/{eventId}", async (HttpContext context, string eventId) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["reader", "exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            try
            {
                var record = service.Get(eventId);
                if (record is null)
                {
                    return Error(404, "not_found", "The audit event was not found.");
                }

                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.read",
                    "data_access",
                    "read",
                    new { eventId });
                return Results.Json(record, Json);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/export", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            if (!TryParseQuery(context.Request.Query, 10000, 10000, out var query, out var error))
            {
                return Error(400, "invalid_query", error!);
            }

            try
            {
                var rows = service.Export(query!, 10000);
                var builder = new StringBuilder();
                foreach (var row in rows)
                {
                    builder.Append(JsonSerializer.Serialize(row, Json)).Append('\n');
                }

                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.export",
                    "data_access",
                    "export",
                    new
                    {
                        filters = AuditQueryParser.Filters(query!),
                        exported = rows.Count,
                    });
                return Results.File(
                    Encoding.UTF8.GetBytes(builder.ToString()),
                    "application/x-ndjson",
                    $"audit-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssZ}.ndjson");
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapGet("/v1/integrity", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["reader", "exporter", "admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            try
            {
                var report = service.VerifyIntegrity();
                RecordAccess(
                    service,
                    context,
                    identity,
                    "audit.integrity.verified",
                    "system",
                    "verify",
                    new
                    {
                        valid = report.Valid,
                        eventsChecked = report.EventsChecked,
                    });
                return Results.Json(report, Json);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        app.MapPost("/v1/retention/purge", async (HttpContext context) =>
        {
            var auth = await AuthorizeAsync(
                    context,
                    tokenStore,
                    service,
                    ["admin"])
                .ConfigureAwait(false);
            if (auth.Error is not null)
            {
                return auth.Error;
            }

            var identity = auth.Identity!;

            AuditRetentionRequest? request;
            try
            {
                request = await JsonSerializer.DeserializeAsync<AuditRetentionRequest>(
                        context.Request.Body,
                        Json,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error(400, "invalid_json", "The retention body is not valid JSON.");
            }

            if (request is null)
            {
                return Error(400, "invalid_json", "A retention body is required.");
            }

            try
            {
                var result = service.PurgeBefore(request.Before, identity.Name, identity.Name);
                return Results.Json(result, Json);
            }
            catch (AuditRequestException exception)
            {
                return Error(exception.StatusCode, exception.Code, exception.Message);
            }
            catch (AuditUnavailableException)
            {
                return Error(503, "audit_unavailable", "The audit store is not available.");
            }
        });

        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var address = BoundAddress(app);
            var tokenFile = WriteRuntimeTokenFile(dataDirectory, runtime);
            var discovery = WriteDiscoveryFile(dataDirectory, address, tokenFile);
            return new AuditServerHandle(
                app,
                address,
                service,
                new AuditServerTokenSet(
                    producer.Token,
                    reader.Token,
                    exporter.Token,
                    admin.Token,
                    runtime.Token,
                    tokenFile,
                    discovery));
        }
        catch
        {
            await app.StopAsync().ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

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
        string tokenFile)
    {
        var path = Path.Combine(dataDirectory, "audit-service.json");
        var temporary = path + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(
                new
                {
                    url = new Uri(address, "v1/").ToString(),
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
